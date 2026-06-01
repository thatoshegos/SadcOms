# SADC OMS — Architecture, Design & SQL Answers

> **Author's note:** This document addresses all required Architecture & Design questions (Part 2)
> and the SQL section. It also includes a full code-level summary of the implementation.
> Assumptions and trade-offs are called out explicitly throughout.

---

## Table of Contents

1. [Code Summary — What Was Built](#1-code-summary--what-was-built)
2. [SOLID Principles Applied](#2-solid-principles-applied)
3. [Architecture & Design Questions](#3-architecture--design-questions)
   - Q1: System Architecture
   - Q2: Scaling to 50k Orders/Min
   - Q3: Message Reliability
   - Q4: API Versioning Strategy
   - Q5: Security — Microsoft Entra / JWT
   - Q6: Testing Strategy (Test Pyramid)
   - Q7: Observability
   - Q8: Performance Considerations
   - Q9: Data Retention & POPIA Compliance
   - Q10: When GraphQL Makes Sense
4. [SQL Section](#4-sql-section)
5. [Assumptions & Trade-offs](#5-assumptions--trade-offs)

---

## 1. Code Summary — What Was Built

### Overview

The SADC Order Management System is a full-stack, event-driven application built across four deployable units:

| Unit | Technology | Responsibility |
|---|---|---|
| `API` | ASP.NET Core 8, EF Core, SQL Server | REST API, business logic, outbox relay |
| `Worker` | .NET 8 Worker Service, RabbitMQ.Client | Event consumer, fulfillment simulation |
| `Web` | React 18, TypeScript, Vite | SPA frontend |
| `Tests` | xUnit, FluentAssertions, Moq, EF InMemory | Unit + controller-layer tests |


---

### Backend — `API/`

#### `Models/Entities.cs`
Defines the five core persistence entities:

- **`Customer`** — `Id (Guid)`, `Name`, `Email`, `CountryCode (ISO 3166-1 alpha-2)`, `CreatedAt`. One-to-many with `Order`.
- **`Order`** — `Id`, `CustomerId`, `Status (enum-as-string)`, `CurrencyCode (ISO 4217)`, `TotalAmount (decimal 18,4)`, `RowVersion (timestamp)`. The `RowVersion` column is a SQL Server `rowversion` type, providing automatic optimistic concurrency without application-level version management.
- **`OrderLineItem`** — `Id`, `OrderId`, `ProductSku`, `Quantity (int > 0)`, `UnitPrice (decimal ≥ 0)`. Cascade-deleted with the parent order.
- **`OutboxMessage`** — Implements the transactional outbox pattern. Stores `EventType`, `Payload (JSON)`, `ProcessedAt (nullable)`, `RetryCount`, and `Error`. Rows with `ProcessedAt = null` are unprocessed.
- **`IdempotencyRecord`** — Keyed by the client-supplied `Idempotency-Key` header value. Stores the serialised response body and HTTP status code so duplicate requests get the exact same response.

#### `Models/SadcRegionalData.cs`
The regional intelligence layer. Two static classes:

**`SadcRegionalData`** — A compile-time dictionary mapping every SADC country code to its accepted ISO 4217 currency codes:
- Standard members (e.g., `ZA → [ZAR]`, `BW → [BWP]`)
- CMA members get two entries: own currency + ZAR (e.g., `NA → [NAD, ZAR]`)
- Zimbabwe gets three: `ZW → [ZWL, USD, ZAR]` reflecting its multi-currency regime
- `IsValidPairing(country, currency)` does a case-insensitive dictionary lookup — O(1)
- `GetAcceptedCurrencies(country)` used in `CustomerResponse` so the client knows which currencies are valid before order creation

**`OrderStatusTransitions`** — A static dictionary-of-hashsets encoding the finite state machine:
```
Pending   → {Paid, Cancelled}
Paid      → {Fulfilled, Cancelled}
Fulfilled → {}   (terminal)
Cancelled → {}   (terminal)
```
`IsAllowed(from, to)` is O(1) and the single source of truth for transition validation across controllers and tests.

#### `Models/DTOs.cs`
All request/response contracts as C# 12 `record` types (immutable, value-equality, concise syntax):
- `CreateCustomerRequest`, `CustomerResponse` — `CustomerResponse.FromEntity(Customer)` is a static factory to keep mapping logic off the entity
- `CreateOrderRequest`, `OrderResponse`, `OrderLineItemResponse` — `OrderResponse.FromEntity(Order)` assembles the full graph
- `UpdateOrderStatusRequest` — single field `NewStatus (OrderStatus enum)`
- `PagedResult<T>` — generic wrapper with `TotalCount`, `Page`, `PageSize`, `TotalPages`; `Create` static factory handles ceiling division
- `OrderCreatedEvent`, `FxRate`, `OrderZarReportItem` — messaging and reporting contracts

#### `Data/AppDbContext.cs`
EF Core `DbContext` with explicit `OnModelCreating` configuration (no data annotations on entities — separation of mapping from domain):
- Precision `(18, 4)` on all monetary columns
- `HasConversion<string>()` on `OrderStatus` — stores human-readable strings (`"Pending"`, `"Paid"`) not integers, making DB debugging simpler and migrations safer when enum values are reordered
- `IsRowVersion()` on `Order.RowVersion` — maps to SQL Server `rowversion`, auto-updated on every `UPDATE`
- `OnDelete(DeleteBehavior.Restrict)` on `Order → Customer` FK — prevents accidental cascade-deletes of customers who have orders
- `OnDelete(DeleteBehavior.Cascade)` on `OrderLineItem → Order` — line items are meaningless without their order
- Index strategy: `Email (unique)`, `CountryCode`, `Orders.CustomerId`, `Orders.Status`, `Orders.CreatedAt`, `OutboxMessages.ProcessedAt`, `OutboxMessages.CreatedAt`, `IdempotencyRecords.CreatedAt` — each chosen to cover a specific query pattern (see SQL section for analysis)
- `SeedAsync()` — five realistic SADC customers (ZA, BW, ZW, SZ) created at startup if the table is empty

#### `Messaging/RabbitMqPublisher.cs`
Two responsibilities, one file:

**`RabbitMqPublisher : IEventPublisher`** — Manages a single long-lived `IConnection` / `IModel` (appropriate for a publisher; consumers use separate channels). On construction it declares a durable topic exchange `sadc.oms` and binds two queues:
- `order.created` ← routing key `OrderCreated`
- `order.status.changed` ← routing key `OrderStatusChanged`

`EnqueueAsync<T>` adds an `OutboxMessage` to the current `DbContext` change tracker without calling `SaveChangesAsync` — the caller controls the transaction boundary. This is the critical design decision that enables atomicity.

`PublishAsync` writes a persistent (`Delivery-Mode: 2`) message with `ContentType: application/json` and `Timestamp` to the exchange. Used only by the relay.

**`OutboxRelayService : BackgroundService`** — Polls every 5 seconds. Per batch:
1. Reads up to 20 unprocessed outbox rows ordered by `CreatedAt` (FIFO delivery order)
2. For each row, calls `PublishAsync`; on success sets `ProcessedAt = UtcNow`
3. On failure, increments `RetryCount` and records the error message
4. Rows with `RetryCount >= 5` are abandoned (would be moved to a dead-letter queue in production)
5. Single `SaveChangesAsync` per batch — efficient bulk update

#### `Middleware/IdempotencyMiddleware.cs`
Two middleware classes registered in `Program.cs`:

**`CorrelationIdMiddleware`** — Reads `X-Correlation-ID` from incoming headers or generates a new `Guid.NewGuid().ToString("N")`. Pushes the value into `Serilog.LogContext` so every log line in that request includes the correlation ID. Echoes the value back in the response header.

**`IdempotencyMiddleware`** — Only activates for `POST`/`PUT` requests under `/api` that carry an `Idempotency-Key` header. Intercepts the response by replacing `context.Response.Body` with a `MemoryStream`, capturing the serialised response after the downstream pipeline runs, then persisting an `IdempotencyRecord`. On a repeat call, short-circuits and writes the cached response directly — the controller never executes.

#### `Services/FxProvider.cs`
`MockedFxProvider : IFxProvider` — 18 hard-coded SADC currency rates to ZAR (representative Q1 2024 values). Uses `IMemoryCache` with a 1-hour absolute expiry. `GetOrCreate` is used (not `GetOrCreateAsync`) because the computation is synchronous — avoids unnecessary `Task` allocation on cache hits.

`ConvertToZar(decimal amount, decimal rate)` is a `static` method (no instance needed) using `MidpointRounding.AwayFromZero` — the standard banker's/financial rounding convention where 0.5 rounds up (e.g., 10.555 → 10.56).

CMA currencies always return rate `1.0000m` because NAD, LSL, SZL are legally pegged to ZAR.

#### `Validators/RequestValidators.cs`
FluentValidation validators:
- `CreateCustomerValidator` — validates `Name` (non-empty, ≤200), `Email` (RFC-compliant, ≤320), `CountryCode` (exactly 2 chars, must be in `SadcRegionalData.SadcCountryCodes`). Produces a human-readable error listing all valid SADC codes.
- `CreateOrderValidator` — validates `CustomerId` (non-empty), `CurrencyCode` (3 alpha chars), `LineItems` (non-empty, ≤100), delegates to `OrderLineItemValidator`.
- `OrderLineItemValidator` — `ProductSku` non-empty, `Quantity > 0`, `UnitPrice >= 0`.

Note: currency/country pairing validation is in the controller (not the validator) because it requires a database lookup for the customer's country — validators should be pure and not depend on async I/O.

#### `Controllers/`

**`CustomersController`** — `POST /api/customers` runs FluentValidation then checks for email uniqueness. `GET /api/customers/{id}` uses `FindAsync` (PK lookup). `GET /api/customers` builds a dynamic query with optional `Contains` search on Name/Email/CountryCode, `OrderBy(Name)`, `Skip/Take` pagination, `pageSize` capped at 100.

**`OrdersController`** — `POST /api/orders`:
1. FluentValidation
2. Customer existence check
3. SADC country/currency pairing check (business rule)
4. Build `Order` + `OrderLineItem` graph
5. Call `RecalculateTotal()` — server-side, never trusts client `totalAmount`
6. `EnqueueAsync` to add outbox row to change tracker
7. Single `SaveChangesAsync` — atomic commit of order + outbox row
8. Return `201 Created` with full `OrderResponse`

`PUT /api/orders/{id}/status` handles idempotent same-status update (returns 200), FSM validation, and catches `DbUpdateConcurrencyException` for the `RowVersion` conflict case (returns 409).

`GET /api/orders` supports `customerId`, `status`, `page`, `pageSize`, `sort` parameters. Sort is a switch expression on the query parameter string.

**`ReportsController`** — `GET /api/reports/orders/zar` fetches orders in pages, resolves unique currencies in a single batch (minimising cache calls), converts each total using `MockedFxProvider.ConvertToZar`, and returns the page plus `GrandTotalZar` and generation metadata. `GET /api/reports/fx-rates` returns all rates for debugging/display.

#### `Program.cs`
Startup wiring:
- EF Core with SQL Server, `EnableRetryOnFailure(5)` for transient fault handling
- `IConnectionFactory` as singleton (RabbitMQ connection is expensive to create)
- `RabbitMqPublisher` as scoped (one per request — shares the `DbContext`)
- `OutboxRelayService` as `IHostedService`
- FluentValidation validators as scoped
- `MockedFxProvider` as singleton (in-memory cache is per-instance)
- Serilog with console + rolling file sinks
- Swagger at root (`RoutePrefix = ""`) in Development
- Middleware order: Serilog → CorrelationId → Idempotency → CORS → Controllers
- Auto-migration + seeding on startup (wrapped in try/catch for Docker startup ordering)

---

### Worker — `Worker/`

#### `OrderCreatedConsumer.cs`
Implements `BackgroundService`. On `ExecuteAsync`:
1. `ConnectWithRetryAsync` — exponential back-off (2^attempt seconds, max 30s) until RabbitMQ is reachable. Critical for Docker startup ordering where the broker may not be ready.
2. `BasicQos(prefetchCount: 10)` — limits in-flight messages per consumer to 10, preventing a slow consumer from being overwhelmed.
3. `EventingBasicConsumer` with `autoAck: false` — messages only acknowledged after successful processing (at-least-once delivery guarantee).
4. `ProcessMessageAsync` deserialises the JSON payload, logs key fields, calls `SimulateFulfillmentAllocationAsync`.
5. `SimulateFulfillmentAllocationAsync` — introduces 50–300ms random delay and a 10% random failure rate to test the retry path realistically.
6. On failure, `BasicNack(requeue: true)` with exponential delay. After `MaxRetries = 3`, `BasicNack(requeue: false)` — message is dropped (would go to DLX in production).

---

### Frontend — `Web/`

#### `types/index.ts`
Complete TypeScript type definitions mirroring every backend DTO. Also exports:
- `SADC_COUNTRIES` — record mapping country codes to display names (used in dropdowns)
- `STATUS_COLORS` — record mapping `OrderStatus` to hex colour strings (used in `StatusBadge`)
- `ORDER_STATUS_NUMERIC` — record mapping string status to enum integer (needed for PUT requests)

#### `api/client.ts`
`ApiException` extends `Error` carrying the full `ApiError` object (title, detail, validation errors). The `request<T>` generic handles all HTTP verbs, injects `Content-Type`, optionally adds `Idempotency-Key`, and throws `ApiException` on non-2xx. Three API namespaces: `customersApi`, `ordersApi`, `reportsApi`.

#### `hooks/useAsync.ts`
`useAsync<T>(fetcher, deps)` — data-fetching hook. Uses `useRef` to hold the latest fetcher reference (avoids stale closure) and `useCallback` for the run function. Returns `{ data, loading, error, validationErrors, refetch }`.

`useMutation<TInput, TOutput>(mutator)` — mutation hook. Returns `{ mutate, loading, error, validationErrors, reset }`. `mutate` returns `TOutput | null` — callers check for null to know if navigation should occur.

#### `components/shared.tsx`
18 reusable primitives built with inline styles (no CSS framework dependency):
- Layout: `Card`, `PageHeader`, `Table`, `Th`, `Td`
- Interaction: `Button` (primary/secondary/danger variants, sm/md sizes), `Field`, `Input`, `Select`
- Feedback: `Spinner` (CSS animation), `ErrorAlert` (with validation error list), `StatusBadge` (coloured pill), `Pagination`
- Formatters: `formatCurrency` (wraps `Intl.NumberFormat`), `formatDate`
- Global style injection (spin animation, box-sizing reset)

#### Pages

**`CustomerList`** — Debounced search input (350ms), passes `debouncedSearch` to query deps so the API isn't called on every keystroke. Shows country code badge + country name + accepted currencies. "New Order" quick-action link per row.

**`CreateCustomer`** — Country dropdown populated from `SADC_COUNTRIES`. CMA informational note. On success navigates to customer list.

**`OrderList`** — Status filter (maps string to numeric enum), sort selector, refresh button. Status badge per row. Pagination.

**`CreateOrder`** — Fetches customer by GUID as the user types (debounced by `useEffect` on `customerId`). Populates currency dropdown from `customer.acceptedCurrencies` — impossible to select an invalid currency for the customer's country. Dynamic line item rows (add/remove). Live total preview. Idempotency key generated per submission (`create-order-${customerId}-${Date.now()}`).

**`OrderDetail`** — Shows info grid, allowed transition buttons (red for Cancelled, blue for others), disabled during in-flight request, idempotency key per transition. Technical details `<details>` block with raw JSON for debugging. Line items table with sub-total per row and grand total row.

**`ZarReport`** — Summary card showing grand total and order count. Paginated table with original amount, FX rate, and ZAR equivalent. Informational note about mocked rates and CMA peg.

---

### Tests — `Tests/API.Tests/`

#### Domain tests (pure unit, no I/O)
- **`SadcRegionalDataTests`** — 17 test cases covering valid pairings, CMA relationships, invalid pairings, non-SADC countries, case-insensitivity, default currency, member count, CMA set membership.
- **`OrderStatusTransitionTests`** — 10 test cases covering all valid transitions, all invalid transitions, terminal states returning empty transition sets, Pending and Paid transition counts.
- **`OrderTotalCalculationTests`** — 6 test cases: single line item, multi-line, zero price (free items), empty (zero total), client tamper (server recalculates), large quantities (no overflow).

#### Validator tests
- **`ValidatorTests`** — `CreateCustomerValidator` (8 cases: valid, empty name, invalid emails, non-SADC/invalid country codes, all valid SADC codes). `CreateOrderValidator` (6 cases: valid, empty line items, zero/negative qty, negative price, zero price, invalid currency code).

#### Service tests
- **`FxProviderTests`** — 8 cases: CMA currencies are 1:1, ZAR→ZAR=1, BWP positive rate, caching (same `CachedAt` on second call), rounding table (5 parametrised cases), unknown currency defaults to 1:1.

#### Controller tests (EF InMemory)
- **`CustomersControllerTests`** — 6 cases: 201 created, 409 duplicate email, 400 invalid country, 200 get by ID, 404 not found, list search filtering, pageSize cap.
- **`OrdersControllerTests`** — 9 cases: 201 created with event enqueued, 400 invalid currency for country, CMA ZAR accepted, server-side total, status transition 200, invalid transition 400, idempotent same-status 200, 404 not found.

---

## 2. SOLID Principles Applied

### Single Responsibility Principle (SRP)

Every class has exactly one reason to change:

- `SadcRegionalData` — knows only about SADC country/currency rules. Changes only if SADC membership or CMA changes.
- `OrderStatusTransitions` — knows only about the order FSM. Changes only if the business adds a new status.
- `MockedFxProvider` — knows only about FX rates and caching. Changes only if the rate source or caching strategy changes.
- `OutboxRelayService` — knows only about polling the outbox and delegating to `IEventPublisher`. Changes only if the relay schedule or batch size changes.
- `IdempotencyMiddleware` — knows only about request deduplication. Changes only if the idempotency storage mechanism changes.
- `CorrelationIdMiddleware` — knows only about propagating correlation IDs. Completely independent.
- Each controller handles only one aggregate root.

### Open/Closed Principle (OCP)

- `IFxProvider` interface — the API is closed to modification but open to extension. Swap `MockedFxProvider` for `SarbFxProvider` without touching any controller or test.
- `IEventPublisher` interface — swap the RabbitMQ implementation for an Azure Service Bus implementation without changing `OrdersController`.
- `OrderStatusTransitions` dictionary — adding a new status (`OnHold`) requires adding one entry to the dictionary, not modifying any `switch` statement.
- `PagedResult<T>` — generic; works for any entity type without modification.

### Liskov Substitution Principle (LSP)

- `MockedFxProvider` fully honours the `IFxProvider` contract. A real `SarbFxProvider` implementing the same interface would be substitutable without callers noticing.
- `RabbitMqPublisher` honours `IEventPublisher`. An `AzureServiceBusPublisher` would be substitutable.
- All `BackgroundService` subclasses (`OutboxRelayService`, `OrderCreatedConsumer`) override only `ExecuteAsync` — they are safe substitutes for `IHostedService`.

### Interface Segregation Principle (ISP)

- `IEventPublisher` exposes exactly two methods: `EnqueueAsync` (for controllers writing to the outbox) and `PublishAsync` (for the relay calling the broker). Controllers never need to call `PublishAsync`. The relay never needs to touch `DbContext` directly.
- `IFxProvider` exposes only `GetRateToZarAsync` and `GetFxRateAsync`. Callers needing just the scalar rate use the former; callers needing metadata (`CachedAt`) use the latter.

### Dependency Inversion Principle (DIP)

- `OrdersController` depends on `IEventPublisher` (abstraction), not `RabbitMqPublisher` (concrete). This is why all controller tests can inject a `Mock<IEventPublisher>` without spinning up RabbitMQ.
- `ReportsController` depends on `IFxProvider`, not `MockedFxProvider`.
- All services are wired in `Program.cs` — the composition root — not within the classes themselves.
- EF Core's `DbContext` is injected (not newed), enabling EF InMemory substitution in tests.

---

## 3. Architecture & Design Questions

### Q1: How You Structured the System Architecture

```
                       ┌─────────────────────────────────────────────────────┐
                       │                 Client Layer                         │
                       │  React SPA (Vite) — TypeScript, hooks, typed API    │
                       └──────────────────────┬──────────────────────────────┘
                                              │ HTTPS / REST
                       ┌──────────────────────▼──────────────────────────────┐
                       │              API Layer (ASP.NET Core 8)              │
                       │                                                      │
                       │  ┌─────────────┐  ┌──────────────┐  ┌───────────┐  │
                       │  │  Middleware  │  │  Controllers │  │Validators │  │
                       │  │ Correlation  │  │  Customers   │  │ FluentVal │  │
                       │  │ Idempotency  │  │  Orders      │  └───────────┘  │
                       │  └─────────────┘  │  Reports     │                  │
                       │                   └──────┬───────┘                  │
                       │  ┌─────────────┐         │                          │
                       │  │  Services   │         │                          │
                       │  │ FxProvider  │◄────────┘                          │
                       │  │ (IMemCache) │                                    │
                       │  └─────────────┘                                    │
                       │                                                      │
                       │  ┌──────────────────────────────────────────────┐   │
                       │  │              Domain / Models                  │   │
                       │  │  Entities  │  DTOs  │  SadcRegionalData      │   │
                       │  │  OrderStatusTransitions  │  Validators        │   │
                       │  └──────────────────────────────────────────────┘   │
                       │                                                      │
                       │  ┌──────────────┐    ┌──────────────────────────┐   │
                       │  │  AppDbContext│    │   OutboxRelayService     │   │
                       │  │  (EF Core)   │───▶│   (BackgroundService)   │   │
                       │  └──────┬───────┘    └──────────┬───────────────┘   │
                       └─────────┼──────────────────────┼───────────────────┘
                                 │                       │
              ┌──────────────────▼──┐           ┌───────▼────────────────┐
              │   SQL Server 2022   │           │   RabbitMQ 3.13        │
              │   (EF Migrations)   │           │  Exchange: sadc.oms    │
              │   Tables:           │           │  Queues:               │
              │   - Customers       │           │   - order.created      │
              │   - Orders          │           │   - order.status.chg   │
              │   - OrderLineItems  │           └───────────┬────────────┘
              │   - OutboxMessages  │                       │
              │   - Idempotency     │           ┌───────────▼────────────┐
              └─────────────────────┘           │   Worker Service       │
                                                │  OrderCreatedConsumer  │
                                                │  - manual-ack          │
                                                │  - prefetch limit      │
                                                │  - exponential retry   │
                                                │  - fulfillment sim     │
                                                └────────────────────────┘
```

**Architectural patterns applied:**

| Pattern | Where | Purpose |
|---|---|---|
| Layered Architecture | API → Domain → Data | Clear separation; domain never references infrastructure |
| Repository via EF Core | `AppDbContext` | Abstracts SQL; swappable in tests |
| Transactional Outbox | `OutboxMessage` + `OutboxRelayService` | Atomic command + event without distributed transactions |
| CQRS (light) | Read queries avoid `Include` on writes | Commands and queries have distinct query shapes |
| FSM | `OrderStatusTransitions` | Explicit, testable state machine |
| Middleware Pipeline | Correlation → Idempotency → Controllers | Cross-cutting concerns isolated from business logic |
| Options Pattern | `appsettings.json` + `IConfiguration` | Environment-specific config without code changes |

---

### Q2: How the System Could Scale to 50k Orders/Min Peak Writes

50,000 orders/min = **~833 orders/second**. Each order write involves:
1. Customer existence check (SELECT)
2. Order + line items INSERT
3. OutboxMessage INSERT
4. Commit

At ~3ms per transaction on SQL Server (local), theoretical max is ~333 TPS on a single DB node. Reaching 833 TPS requires horizontal and vertical scaling across the stack.

#### Database Tier

```
Write path: API → SQL Server Primary (synchronous)
Read path:  API → SQL Server Read Replica (async replication)
```

**Vertical scaling first** — SQL Server benefits enormously from RAM (buffer pool). A 32-core, 256GB RAM instance on Azure SQL Business Critical can sustain 2,000–5,000 write TPS with proper indexing.

**Connection pooling** — EF Core uses ADO.NET connection pooling by default. At 833 TPS you need `Max Pool Size = 200+`. Configure in the connection string.

**Partitioning** — Partition `Orders` and `OrderLineItems` by `CreatedAt` (monthly or quarterly). New orders always land in the current partition. Queries filtered by date range access far fewer pages. See SQL section for DDL.

**Sharding by CustomerId** — If a single SQL Server instance is insufficient, shard across multiple database nodes using consistent hashing on `CustomerId`. All orders for a customer land in the same shard, making per-customer queries efficient without cross-shard joins.

**Filtered indexes** — Index `Orders (Status) WHERE Status IN ('Pending', 'Paid')` instead of all statuses. Terminal states (Fulfilled, Cancelled) represent ~80% of rows but are rarely queried in the hot path.

#### Application Tier

**Horizontal API scaling** — Deploy multiple API instances behind a load balancer (Azure Front Door / NGINX). APIs are stateless (no in-memory session). The `IMemoryCache` for FX rates is per-instance — acceptable since all instances will converge to the same rates within the 1h TTL window. For strict consistency, move to Redis distributed cache.

**CQRS split** — Separate read and write models:
- **Write model:** current API targeting the SQL Server primary
- **Read model:** a separate read-optimised service (or endpoint) backed by Elasticsearch or a read replica, handling the `GET /api/orders` list queries which do not need transactional consistency

**Async order creation** — For extreme peak load, change `POST /api/orders` to return `202 Accepted` immediately after writing to an intake queue (Kafka or RabbitMQ), with a background processor doing the actual DB write. This decouples the write path from SQL Server latency.

```
Client → API (validate + enqueue) → 202 Accepted
                                  → Kafka topic
                                  ← Order processor (batch insert)
                                  → SQL Server
```

#### Messaging Tier

**RabbitMQ clustering** — Three-node RabbitMQ cluster with quorum queues (replication factor 3) replacing classic mirrored queues. Quorum queues use the Raft consensus algorithm and are the recommended HA approach as of RabbitMQ 3.8+.

**Kafka alternative** — At 50k orders/min the event volume is 50k `OrderCreated` messages/min. Kafka handles millions of messages/sec per partition. Consider migrating to Kafka for:
- Retention/replay (reprocess events without re-reading the DB)
- Consumer group auto-rebalancing
- Built-in backpressure via consumer lag metrics

**Worker scaling** — Scale `OrderCreatedConsumer` horizontally. RabbitMQ will round-robin messages across multiple consumers in the same queue. Each consumer has its own prefetch limit (currently 10). 10 workers × 10 prefetch = 100 in-flight messages.

#### Outbox Relay Optimisation

At 833 TPS, the outbox relay's 5-second poll cycle with batches of 20 creates a bottleneck. Mitigations:
1. Increase batch size to 500
2. Reduce poll interval to 500ms
3. Add multiple `OutboxRelayService` instances that each take a `UPDLOCK` on unprocessed rows to avoid conflicts
4. Replace polling with SQL Server `SqlDependency` or `LISTEN/NOTIFY` (PostgreSQL) for push-based relay

#### Summary Scaling Roadmap

| Phase | Target TPS | Change |
|---|---|---|
| Current | ~50 | Single SQL Server, single API, single worker |
| Phase 1 | ~500 | Scale out API (3 instances), add read replica, tune indexes + partitioning |
| Phase 2 | ~833 | Async intake (Kafka), CQRS split, SQL Server Business Critical, Redis cache |
| Phase 3 | 5000+ | DB sharding by CustomerId, Kafka consumers scaled to 20+ workers |

---

### Q3: How You Would Ensure Message Reliability

Reliability means **no message loss** and **eventual processing** even if any component crashes at any point.

#### Current Implementation — Outbox Pattern

The system already implements the outbox pattern which is the gold standard for reliable messaging in transactional systems:

```
┌──────────────────────────────────────────────────────┐
│  Database Transaction (atomic)                       │
│                                                      │
│   INSERT INTO Orders (...)                           │
│   INSERT INTO OutboxMessages (EventType, Payload)    │
│                                                      │
└──────────────────────────────────────────────────────┘
         │
         │ OutboxRelayService polls every 5s
         ▼
   READ unprocessed rows
         │
         ▼
   PUBLISH to RabbitMQ
         │
         ▼
   UPDATE OutboxMessages SET ProcessedAt = NOW()
```

**Guarantee:** If the API crashes after `SaveChangesAsync` but before `PublishAsync`, the outbox row survives in SQL Server. On restart, `OutboxRelayService` picks it up and publishes. The order is never lost.

**Guarantee:** If RabbitMQ is unavailable, rows accumulate in the outbox. When RabbitMQ recovers, the relay drains them in order. No messages are lost.

#### Consumer Side — Manual Acknowledgement

The `OrderCreatedConsumer` uses `autoAck: false`:
```
Receive message
    │
    ├── Success → BasicAck (remove from queue)
    │
    └── Failure → BasicNack (requeue: true) + exponential delay
                      │
                      └── After 3 retries → BasicNack (requeue: false)
                                               → DLX (Dead Letter Exchange)
```

**Guarantee:** If the worker crashes after receiving but before acking, RabbitMQ re-delivers to another consumer when the connection drops.

#### Production Enhancements

**Dead Letter Exchange (DLX):**
```csharp
// Declare main queue with DLX policy
channel.QueueDeclare("order.created", durable: true, arguments: new Dictionary<string, object> {
    ["x-dead-letter-exchange"] = "sadc.oms.dlx",
    ["x-dead-letter-routing-key"] = "order.created.failed"
});
// Inspect DLX queue for failed messages, alert on-call engineers
```

**Publisher Confirms (for direct publishing paths):**
```csharp
channel.ConfirmSelect(); // Enable publisher confirms mode
channel.BasicPublish(...);
channel.WaitForConfirmsOrDie(timeout: TimeSpan.FromSeconds(5));
// Throws if broker did not confirm — retry or re-enqueue
```

**Idempotent consumers:** The `OrderCreatedConsumer` should check if fulfillment was already allocated for this `OrderId` before processing. At-least-once delivery means the same message may arrive twice.

**Message deduplication:** Use RabbitMQ's `x-message-id` header + a processed-message store (Redis SET with 24h TTL) to deduplicate re-delivered messages at the consumer.

**Quorum queues** replace classic mirrored queues for stronger durability guarantees (Raft consensus, synchronous replication to quorum of nodes).

---

### Q4: API Versioning Strategy

**Recommended approach: URI path versioning** for this system.

```
/api/v1/customers
/api/v1/orders
/api/v2/orders    ← breaking changes in v2
```

**Rationale for URI versioning over header/content-negotiation:**
- Immediately visible in browser, logs, and Postman — no header inspection needed
- Proxy/CDN routing by URL prefix is trivial
- Simpler for consumers — no `Accept: application/vnd.sadc.v2+json` header management
- GraphQL APIs use the same URL but schema versioning; REST APIs are clearer with URL versioning

**Implementation in ASP.NET Core:**

```csharp
// Program.cs — add versioning package: Asp.Versioning.Mvc
builder.Services.AddApiVersioning(opts => {
    opts.DefaultApiVersion = new ApiVersion(1, 0);
    opts.AssumeDefaultVersionWhenUnspecified = true;
    opts.ReportApiVersions = true;  // adds api-supported-versions response header
})
.AddApiExplorer(opts => {
    opts.GroupNameFormat = "'v'VVV";
    opts.SubstituteApiVersionInUrl = true;
});

// Controller
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/orders")]
public class OrdersV1Controller : ControllerBase { ... }

[ApiController]
[ApiVersion("2.0")]
[Route("api/v{version:apiVersion}/orders")]
public class OrdersV2Controller : ControllerBase { ... }
```

**Versioning lifecycle:**
- **v1** — current implementation
- **v2** — introduce when breaking changes are needed (e.g., renaming `TotalAmount` to `OrderTotal`, adding mandatory `RegionCode`)
- v1 is maintained for 12 months post-v2 launch, then deprecated (add `[ApiVersion("1.0", Deprecated = true)]`)
- Response header `api-deprecated-versions: 1.0` warns consumers
- Swagger generates separate spec documents per version via Swashbuckle + `SwaggerEndpoint("/swagger/v2/swagger.json", "v2")`

**Non-breaking changes** (safe to add to v1 without version bump):
- Adding new optional request fields
- Adding new response fields
- Adding new endpoints
- Adding new query parameters

**Breaking changes** (require v2):
- Removing or renaming fields
- Changing field types
- Changing HTTP status codes for existing scenarios
- Changing pagination structure

---

### Q5: Security Considerations Using Microsoft Entra / JWT

**Current state:** Auth is mocked (no authentication middleware). The structure supports adding it in one `Program.cs` change.

#### Authentication — Microsoft Entra (formerly Azure AD)

```csharp
// Program.cs
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApi(builder.Configuration.GetSection("AzureAd"));
// appsettings.json: { "AzureAd": { "TenantId": "...", "ClientId": "...", "Audience": "..." } }

app.UseAuthentication();
app.UseAuthorization();
```

**Token flow:** Client (SPA) uses MSAL.js → acquires access token from Entra → sends as `Authorization: Bearer <token>` → API validates signature, issuer, audience, and expiry using Entra's JWKS endpoint (cached locally).

#### Authorisation — Role-Based

```csharp
// Define roles in Entra App Registration → App Roles
public static class Roles {
    public const string OrderManager = "OrderManager";
    public const string FinanceViewer = "FinanceViewer";
    public const string Admin = "Admin";
}

// Apply to controllers
[Authorize(Roles = Roles.OrderManager)]
[HttpPost]
public async Task<IActionResult> Create(...) { ... }

[Authorize(Roles = $"{Roles.FinanceViewer},{Roles.Admin}")]
[HttpGet("orders/zar")]
public async Task<IActionResult> OrdersInZar(...) { ... }
```

#### API-to-API Authentication (Worker → API)

The Worker Service calls the API via Client Credentials flow (no user involved):
```csharp
// Worker: acquire token for managed identity or service principal
var token = await credential.GetTokenAsync(new TokenRequestContext(["api://sadc-oms/.default"]));
httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
```

#### Additional Security Hardening

**Input validation** — FluentValidation already rejects malformed inputs. Add `[FromBody]` model binding limits:
```csharp
builder.Services.Configure<JsonOptions>(opts => {
    opts.JsonSerializerOptions.MaxDepth = 10;
});
builder.WebHost.ConfigureKestrel(opts => opts.Limits.MaxRequestBodySize = 1_048_576); // 1MB
```

**Rate limiting** — Protect against brute-force and DoS:
```csharp
builder.Services.AddRateLimiter(opts => {
    opts.AddFixedWindowLimiter("api", o => {
        o.PermitLimit = 100;
        o.Window = TimeSpan.FromMinutes(1);
        o.QueueLimit = 10;
    });
});
app.UseRateLimiter();
```

**HTTPS enforcement:**
```csharp
app.UseHsts();      // Strict-Transport-Security header
app.UseHttpsRedirection();
```

**Security headers middleware:**
```csharp
app.Use(async (context, next) => {
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
```

**Secrets management** — Never store connection strings or RabbitMQ passwords in `appsettings.json` in production. Use Azure Key Vault:
```csharp
builder.Configuration.AddAzureKeyVault(
    new Uri("https://sadc-oms-kv.vault.azure.net/"),
    new DefaultAzureCredential());
```

**Sensitive data masking in logs** — Ensure PII (email, name) is not logged at `Information` level. Only log entity IDs:
```csharp
logger.LogInformation("Customer created {CustomerId}", customer.Id); // ✓
logger.LogInformation("Customer {Email} created", customer.Email);   // ✗ — PII in logs
```

**SQL injection** — EF Core parameterises all queries by default. Never use `FromSqlRaw` with user input; always use `FromSqlInterpolated` or parameterised `FromSqlRaw`:
```csharp
// Safe
db.Orders.FromSqlInterpolated($"SELECT * FROM Orders WHERE Id = {id}");
// Unsafe — do not do this
db.Orders.FromSqlRaw($"SELECT * FROM Orders WHERE Id = '{userInput}'");
```

---

### Q6: Testing Strategy (Test Pyramid)

```
                    ▲
                   /E\
                  / 2E\        End-to-End Tests (2%)
                 /─────\       e.g., Playwright UI tests, full Docker stack
                /  Intg  \
               /    15%   \    Integration Tests (15%)
              /─────────────\  e.g., WebApplicationFactory + Testcontainers SQL/RabbitMQ
             /   Unit Tests  \
            /      83%        \ Unit Tests (83%)
           /────────────────────\
```

#### Layer 1 — Unit Tests (83% of suite, currently implemented)

**Philosophy:** Test a single class in complete isolation. No I/O, no network, no database. Run in milliseconds. These are the majority of tests.

**Coverage in this project:**
- `SadcRegionalDataTests` — pure dictionary lookups, O(1), no dependencies
- `OrderStatusTransitionTests` — pure hashset lookups
- `OrderTotalCalculationTests` — pure arithmetic on in-memory objects
- `FxProviderTests` — uses real `MemoryCache` (in-memory, no network)
- Validator tests — pure FluentValidation rule execution

**Characteristics:**
- Fast (< 1ms each), run on every save in IDE
- Deterministic — no flakiness from network/DB
- Test the _what_ not the _how_

#### Layer 2 — Integration Tests (15%)

**Philosophy:** Test the collaboration between components. Use real infrastructure (SQL Server, RabbitMQ) via Testcontainers. Currently represented by `ControllerTests` using EF InMemory (a pragmatic approximation).

**To upgrade to full integration tests:**
```csharp
// Install: Testcontainers.MsSql, Microsoft.AspNetCore.Mvc.Testing
public class OrderApiIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public OrderApiIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder => {
            builder.ConfigureServices(services => {
                // Replace SQL Server with a Testcontainer
                var sqlContainer = new MsSqlBuilder().Build();
                sqlContainer.StartAsync().Wait();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(opts =>
                    opts.UseSqlServer(sqlContainer.GetConnectionString()));
            });
        });
    }

    [Fact]
    public async Task PostOrder_ReturnsCreated_AndEnqueuesOutboxEvent()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest(...));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        // Assert OutboxMessage row exists in DB
    }
}
```

**What integration tests cover that unit tests cannot:**
- Real SQL Server constraint violations (unique email, FK violations)
- EF Core `RowVersion` behaviour (requires actual `rowversion` SQL type)
- Middleware pipeline (idempotency key caching across two HTTP calls)
- Migration correctness (does the schema match the model?)

#### Layer 3 — End-to-End Tests (2%)

**Philosophy:** Verify the system works from the user's perspective. Run against a full Docker Compose stack. Slow, maintained sparingly.

```typescript
// Playwright E2E test
test('customer can create an order and see it in the list', async ({ page }) => {
    await page.goto('http://localhost:3000/customers/new');
    await page.fill('[placeholder*="name"]', 'Thabo Nkosi');
    await page.fill('[placeholder*="email"]', 'thabo@test.co.za');
    await page.selectOption('select', 'ZA');
    await page.click('button:text("Create Customer")');
    await expect(page).toHaveURL('/customers');
    // Navigate to order creation...
});
```

#### Contract Tests

For producer/consumer reliability on RabbitMQ messages, consider Pact contract tests:
- The API (producer) registers what `OrderCreatedEvent` looks like
- The Worker (consumer) registers what fields it needs
- Pact broker validates producer changes don't break consumers

#### Testing What We Don't Test (Acknowledged Gaps)

| Gap | Reason | Mitigation |
|---|---|---|
| Middleware HTTP tests | Requires `WebApplicationFactory` | Add integration tests in production |
| RabbitMQ consumer tests | Requires live broker | Testcontainers + `rabbitmq:3.13-management` image |
| `RowVersion` concurrency | EF InMemory doesn't support it | Testcontainers SQL Server |
| Outbox relay timing | Background service timing is non-deterministic | Mock `IEventPublisher` and verify `EnqueueAsync` call count |

---

### Q7: Observability Approach (Logging, Tracing, Metrics)

#### Current Implementation

**Structured logging via Serilog:**
- Console sink with template including `{CorrelationId}` on every line
- Rolling file sink (`logs/sadc-oms-YYYYMMDD.log`)
- `Serilog.Enrichers.FromLogContext()` — all `LogContext.PushProperty` values appear in every log event
- `UseSerilogRequestLogging` — one log per request: `HTTP POST /api/orders responded 201 in 12.3ms`
- All log calls include structured properties: `logger.LogInformation("Order {OrderId} created for customer {CustomerId}", ...)` — not string concatenation

**Correlation IDs:**
- Every request gets an `X-Correlation-ID` header (generated or client-supplied)
- Pushed into `Serilog.LogContext` for the lifetime of the request
- Echoed in the response header
- Allows filtering all logs for a single request across API → outbox relay → worker

#### Production Observability Stack

```
ASP.NET Core API
    │
    ├── Serilog → OpenTelemetry Exporter → Jaeger / Zipkin (distributed tracing)
    │
    ├── prometheus-net → /metrics endpoint → Prometheus scrape → Grafana dashboards
    │
    └── Serilog → Seq / Elasticsearch → Kibana (log search and alerting)
```

**Distributed Tracing — OpenTelemetry:**
```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
        .AddEntityFrameworkCoreInstrumentation()
        .AddSource("SadcOms.API")
        .AddOtlpExporter());  // Jaeger or Azure Monitor

// In OrdersController — create a custom span
using var activity = Activity.Current?.Source.StartActivity("CreateOrder");
activity?.SetTag("order.customerId", request.CustomerId.ToString());
activity?.SetTag("order.currency", request.CurrencyCode);
```

**Metrics — prometheus-net:**
```csharp
// Install: prometheus-net.AspNetCore
app.MapMetrics("/metrics");

// Custom metrics
private static readonly Counter OrdersCreatedTotal = Metrics
    .CreateCounter("sadc_orders_created_total", "Total orders created", ["currency", "country"]);

private static readonly Histogram OrderTotalAmount = Metrics
    .CreateHistogram("sadc_order_total_zar", "Order total in ZAR",
        new HistogramConfiguration { Buckets = Histogram.ExponentialBuckets(100, 10, 8) });
```

**Key metrics to track:**
- `orders_created_total` — counter by currency and country code
- `order_creation_duration_ms` — histogram (p50, p95, p99)
- `outbox_pending_messages` — gauge (alert if > 100 for > 1 minute)
- `rabbitmq_consumer_lag` — via RabbitMQ management API
- `db_query_duration_ms` — EF Core instrumentation
- `fx_cache_hit_ratio` — counter for cache hits/misses

**Alerts to configure in Grafana:**
- `outbox_pending_messages > 500` → pager alert (relay is failing)
- `order_creation_p99 > 2000ms` → warn (DB contention or network issue)
- `5xx_rate > 1%` over 5 min → pager alert
- `worker consumer lag > 10000` → warn (worker falling behind)

**Health checks:**
```csharp
builder.Services.AddHealthChecks()
    .AddSqlServer(connectionString, name: "sqlserver")
    .AddRabbitMQ(rabbitMqUri, name: "rabbitmq");
app.MapHealthChecks("/health/ready");     // SQL + RabbitMQ
app.MapHealthChecks("/health/live");      // just the process
```

---

### Q8: Performance Considerations (Indexes, Caching, Backpressure)

#### Index Strategy

See the SQL section for full DDL. Summary:

| Table | Column(s) | Type | Purpose |
|---|---|---|---|
| Customers | Email | Unique non-clustered | Duplicate email check (O(log n)) |
| Customers | CountryCode | Non-clustered | Filter by country |
| Orders | CustomerId | Non-clustered | Filter by customer |
| Orders | Status | Filtered NC (Pending, Paid only) | Hot status queries skip 80% of rows |
| Orders | CreatedAt | Non-clustered | Date range queries |
| Orders | (CustomerId, CreatedAt) | Composite NC | `GET /orders?customerId=X&sort=createdAt` — index-only scan |
| OrderLineItems | OrderId | Non-clustered (or clustered) | JOIN performance |
| OutboxMessages | ProcessedAt | Filtered NC (WHERE ProcessedAt IS NULL) | Relay query — only unprocessed rows |
| OutboxMessages | CreatedAt | Non-clustered | FIFO ordering |

**Covering indexes** — Add `INCLUDE` columns to avoid key lookups on common queries:
```sql
CREATE INDEX IX_Orders_CustomerId_CreatedAt
ON Orders (CustomerId, CreatedAt DESC)
INCLUDE (Status, CurrencyCode, TotalAmount);
-- The full SELECT list for order listing is now served from the index alone
```

#### EF Core Query Optimisation

**`AsNoTracking()`** — All read endpoints use `AsNoTracking()`. Disables the change tracker for read-only queries, reducing memory allocation and CPU overhead by ~30% for large result sets.

**Projection (`Select`)** — `GET /api/orders` selects only the columns needed for the list view, not the full entity graph. Avoids loading `RowVersion` bytes unnecessarily.

**Eager loading only when needed** — `GET /api/orders/{id}` uses `Include(o => o.LineItems)` because the detail view needs line items. The list view does not include line items to keep payloads small.

**Avoiding N+1** — The `OrderResponse.FromEntity` mapping is called after `ToListAsync()`. All includes are loaded in a single SQL query with JOIN, not lazy-loaded per row.

#### Caching Strategy

| Cache | Type | TTL | Invalidation |
|---|---|---|---|
| FX rates | `IMemoryCache` (per-instance) | 1 hour | Absolute expiry |
| FX rates (scale-out) | Redis distributed cache | 1 hour | TTL + publish invalidation on rate change |
| Customer country/currency map | Static dictionary | Forever (compile-time) | Code deploy |
| Idempotency records | SQL Server table | 24 hours (query-time filtered) | Scheduled cleanup job |
| Read model (order lists) | Redis + ETag | 30 seconds | Write-through invalidation on order create/update |

**ETag / conditional GET for order lists:**
```csharp
// Response includes ETag based on hash of result + LastModified
Response.Headers.ETag = $"\"{hash}\"";
// Client sends If-None-Match header → 304 Not Modified if unchanged
```

#### Backpressure

**API → RabbitMQ:** The outbox relay uses `Take(20)` per cycle. If RabbitMQ is slow, rows accumulate in the outbox. The API is never blocked — it commits the outbox row to SQL Server and returns 201 immediately. This is inherent backpressure.

**RabbitMQ → Worker:** `BasicQos(prefetchCount: 10)` limits the unacknowledged messages each worker holds. If the worker is slow, messages stay in the queue. RabbitMQ's queue depth is observable via the management API.

**API HTTP backpressure:** .NET Kestrel has a connection limit (`MaxConcurrentConnections`). Combine with rate limiting middleware to shed load gracefully:
```csharp
builder.WebHost.ConfigureKestrel(opts => {
    opts.Limits.MaxConcurrentConnections = 1000;
    opts.Limits.MaxConcurrentUpgradedConnections = 1000;
});
```

**Circuit breaker on downstream calls:** Use Polly for HTTP calls to external services (real FX provider):
```csharp
services.AddHttpClient<IRealFxProvider>()
    .AddTransientHttpErrorPolicy(p => p.RetryAsync(3))
    .AddCircuitBreakerPolicy(5, TimeSpan.FromSeconds(30));
```

---

### Q9: Data Retention and Compliance Considerations (POPIA)

The Protection of Personal Information Act (POPIA) is South Africa's data protection law (effective July 2021), broadly equivalent to GDPR. It applies to any organisation processing personal information of South African data subjects.

#### What PII Does This System Hold?

| Entity | PII Fields | Sensitivity |
|---|---|---|
| Customer | Name, Email | Moderate |
| Order | CustomerId (FK), TotalAmount | Low (financial) |
| OrderLineItem | ProductSku, Quantity, Price | Low |
| OutboxMessage | Payload contains OrderCreatedEvent with CustomerId, amounts | Moderate |
| IdempotencyRecord | Response body may include customer name/email | Moderate |

#### POPIA Requirements and Implementation

**1. Purpose Limitation** — Personal data collected only for order management. Do not use customer email for marketing without explicit consent. Enforce in application code by not exposing email in list responses to non-privileged roles.

**2. Data Minimisation** — The current `CustomerResponse` returns email to the frontend. For list views, consider omitting email and only including it on the detail view for authorised roles.

**3. Right to Erasure (Right to be Forgotten):**
```sql
-- Soft delete: mark as deleted, anonymise PII, retain for financial audit trail
UPDATE Customers
SET Name = 'REDACTED',
    Email = CONCAT('redacted-', Id, '@deleted.invalid'),
    DeletedAt = GETUTCDATE()
WHERE Id = @CustomerId;
-- Orders and financial records are retained for 5 years (tax/audit requirement)
-- but customer PII is anonymised
```

**4. Data Retention Schedules:**

| Data | Retention | Basis |
|---|---|---|
| Customer PII | Duration of relationship + 3 years | POPIA proportionality; customer may request erasure |
| Order/financial records | 5 years after financial year-end | South African tax law (Income Tax Act, s73) |
| OutboxMessages (processed) | 30 days | Debugging; no PII in payload beyond IDs |
| IdempotencyRecords | 24 hours | Technical requirement only |
| Application logs | 90 days | Security audit trail |

**5. Retention enforcement — scheduled cleanup:**
```sql
-- Purge processed outbox messages older than 30 days
DELETE FROM OutboxMessages
WHERE ProcessedAt IS NOT NULL
  AND ProcessedAt < DATEADD(DAY, -30, GETUTCDATE());

-- Purge expired idempotency records
DELETE FROM IdempotencyRecords
WHERE CreatedAt < DATEADD(HOUR, -24, GETUTCDATE());
```
Run as a SQL Server Agent job or a .NET `IHostedService` with a daily `Timer`.

**6. Data at Rest Encryption** — Enable SQL Server Transparent Data Encryption (TDE) on the database. For column-level encryption of high-sensitivity fields (e.g., email), use SQL Server Always Encrypted with keys stored in Azure Key Vault.

**7. Data in Transit** — TLS 1.2+ enforced on all connections. `TrustServerCertificate=false` in production (currently `true` for local dev only).

**8. Data Subject Access Requests (DSAR)** — Add a `GET /api/admin/customers/{id}/export` endpoint (admin-only, Entra-protected) that returns a structured JSON export of all data held for that customer. Required within 30 days of request under POPIA.

**9. Breach Notification** — POPIA requires notifying the Information Regulator and affected data subjects within a reasonable time after a data breach. Implement audit logging on all access to PII: who accessed which record and when. Use Serilog with a separate sink to a tamper-evident audit log store.

**10. Cross-border Transfers** — If the system is deployed in a SADC country other than ZA (e.g., AWS Cape Town region), ensure data does not flow to non-POPIA-equivalent jurisdictions without safeguards (e.g., standard contractual clauses).

**11. Consent Management** — For customer self-registration (via the React SPA), present a privacy notice at account creation. Store consent timestamp and version. Do not use pre-checked boxes.

---

### Q10: When GraphQL Would Make Sense for This System

GraphQL is **not the right primary API pattern** for this system's current scope, but there are specific scenarios where it adds genuine value.

#### When GraphQL Makes Sense Here

**1. Multi-entity dashboards:** The ZAR report page currently makes one API call. A more complex analytics dashboard might need: orders + customer details + FX rates + line item breakdown. With REST, this is 3–4 serial or parallel requests. With GraphQL:
```graphql
query OrderDashboard($customerId: ID!, $fromDate: DateTime!) {
  customer(id: $customerId) {
    name
    countryCode
    orders(fromDate: $fromDate, status: PAID) {
      id
      totalAmount
      zarEquivalent
      lineItems { productSku quantity lineTotal }
    }
  }
  fxRates { fromCurrency rate }
}
```
One round-trip, exact fields requested.

**2. Flexible reporting / BI tools:** Finance teams using tools like Tableau, Metabase, or custom scripts benefit from ad-hoc queries without requiring new REST endpoints for each report shape.

**3. Mobile clients with bandwidth constraints:** A mobile app for field sales agents may need a very different payload shape from the web dashboard. GraphQL lets each client request exactly what it needs — the agent's list view gets `{id, status, totalAmount}` while the desktop gets the full graph.

#### N+1 Problem and Mitigation

The primary technical challenge with GraphQL + EF Core is the N+1 query problem:
```graphql
# This query naively issues N+1 SQL queries:
# 1 query for orders, then 1 per order for lineItems
{ orders { id lineItems { productSku } } }
```

**Solution: DataLoader pattern** (via Hot Chocolate or GraphQL .NET):
```csharp
// DataLoader batches all lineItem requests into a single IN query
public class OrderLineItemsDataLoader : BatchDataLoader<Guid, IReadOnlyList<OrderLineItem>>
{
    protected override async Task<IReadOnlyDictionary<Guid, IReadOnlyList<OrderLineItem>>>
        LoadBatchAsync(IReadOnlyList<Guid> orderIds, CancellationToken ct)
    {
        return await _db.OrderLineItems
            .Where(li => orderIds.Contains(li.OrderId))
            .GroupBy(li => li.OrderId)
            .ToDictionaryAsync(g => g.Key, g => (IReadOnlyList<OrderLineItem>)g.ToList(), ct);
    }
}
```

**EF Core query projection** — Use `.Select()` projections that match the requested GraphQL fields, so EF Core only fetches columns that are actually needed.

#### Schema Design

```graphql
type Query {
  customer(id: ID!): Customer
  customers(search: String, page: Int, pageSize: Int): CustomerConnection!
  order(id: ID!): Order
  orders(
    customerId: ID
    status: OrderStatus
    page: Int
    pageSize: Int
    sort: OrderSort
  ): OrderConnection!
  zarReport(fromDate: DateTime, toDate: DateTime): ZarReport!
  fxRates: [FxRate!]!
}

type Customer {
  id: ID!
  name: String!
  email: String!
  countryCode: String!
  acceptedCurrencies: [String!]!
  orders: [Order!]!
}

type Order {
  id: ID!
  customer: Customer!
  status: OrderStatus!
  currencyCode: String!
  totalAmount: Float!
  zarEquivalent: Float   # computed via FX provider
  createdAt: DateTime!
  lineItems: [OrderLineItem!]!
  allowedTransitions: [OrderStatus!]!
}

enum OrderStatus { PENDING PAID FULFILLED CANCELLED }
```

**Mutations would remain REST** — Mutations (create customer, create order, update status) are better served by REST because:
- REST has well-understood HTTP semantics for status codes (201, 409, 400)
- Idempotency via headers is natively supported
- REST caching (ETags) is simpler than GraphQL cache invalidation
- Swagger/OpenAPI tooling for REST is more mature

#### When GraphQL Is Preferable vs REST

| Scenario | Prefer |
|---|---|
| Multiple consumers with different data needs | GraphQL |
| Mobile clients with limited bandwidth | GraphQL |
| BI/analytics ad-hoc queries | GraphQL |
| Simple CRUD with known payload shapes | REST |
| File upload | REST (multipart) |
| Commands with side effects | REST (clear HTTP semantics) |
| Real-time subscriptions (order status push) | GraphQL Subscriptions or WebSockets |
| Public API with external consumers | REST (wider tooling support) |

**Recommendation:** Add a read-only GraphQL endpoint (Hot Chocolate) alongside the existing REST API for analytical/reporting queries. Keep all mutations as REST. This is a common and effective hybrid pattern.

```csharp
// Program.cs — add alongside existing controllers
builder.Services.AddGraphQLServer()
    .AddQueryType<QueryType>()
    .AddDataLoader<OrderLineItemsDataLoader>()
    .AddProjections()
    .AddFiltering()
    .AddSorting();

app.MapGraphQL("/graphql");
```

---

## 4. SQL Section

### 4.1 Pagination Query for Listing Orders

**Problem:** Efficiently page through orders with optional filters. Two patterns — OFFSET/FETCH and keyset pagination.

#### OFFSET/FETCH (current implementation)

```sql
-- Parameters: @CustomerId UNIQUEIDENTIFIER = NULL,
--             @Status NVARCHAR(20) = NULL,
--             @PageNumber INT = 1,
--             @PageSize INT = 20,
--             @Sort NVARCHAR(50) = 'createdAt'

SELECT
    o.Id,
    o.CustomerId,
    c.Name         AS CustomerName,
    o.Status,
    o.CurrencyCode,
    o.TotalAmount,
    o.CreatedAt,
    -- Total count for pagination metadata (window function — one pass)
    COUNT(*) OVER() AS TotalCount
FROM Orders o
INNER JOIN Customers c ON c.Id = o.CustomerId
WHERE
    (@CustomerId IS NULL OR o.CustomerId = @CustomerId)
    AND (@Status IS NULL OR o.Status = @Status)
ORDER BY
    CASE WHEN @Sort = 'totalAmount_asc'  THEN o.TotalAmount END ASC,
    CASE WHEN @Sort = 'totalAmount_desc' THEN o.TotalAmount END DESC,
    CASE WHEN @Sort = 'status'           THEN o.Status      END ASC,
    o.CreatedAt DESC  -- default
OFFSET (@PageNumber - 1) * @PageSize ROWS
FETCH NEXT @PageSize ROWS ONLY;
```

**Trade-off:** OFFSET degrades at deep pages (e.g., page 5000) because SQL Server must skip all preceding rows. Acceptable for admin UIs where users rarely page past page 10.

#### Keyset Pagination (for APIs / cursor-based)

Better performance at scale — no OFFSET needed. Uses the last-seen row's key as a cursor:

```sql
-- First page (no cursor)
SELECT TOP (@PageSize) o.Id, o.CreatedAt, o.TotalAmount, ...
FROM Orders o
WHERE (@CustomerId IS NULL OR o.CustomerId = @CustomerId)
ORDER BY o.CreatedAt DESC, o.Id DESC;

-- Subsequent pages (cursor = last row's CreatedAt + Id)
SELECT TOP (@PageSize) o.Id, o.CreatedAt, o.TotalAmount, ...
FROM Orders o
WHERE (@CustomerId IS NULL OR o.CustomerId = @CustomerId)
  AND (o.CreatedAt < @LastCreatedAt
       OR (o.CreatedAt = @LastCreatedAt AND o.Id < @LastId))
ORDER BY o.CreatedAt DESC, o.Id DESC;
```

The composite `(CreatedAt, Id)` predicate handles ties in `CreatedAt`. Index `(CreatedAt DESC, Id DESC) INCLUDE (CustomerId, Status, TotalAmount)` makes this an index-only scan.

---

### 4.2 Top Spenders Over Last 90 Days

```sql
-- Top 10 customers by total spend in ZAR-equivalent over last 90 days
-- Assumes a simple FX rate table for demonstration; real system would join to a rates table
WITH SpendCTE AS (
    SELECT
        c.Id                                        AS CustomerId,
        c.Name,
        c.Email,
        c.CountryCode,
        COUNT(DISTINCT o.Id)                        AS OrderCount,
        SUM(o.TotalAmount)                          AS TotalInOriginalCurrency,
        -- Simplified: in production JOIN to an FxRates table
        -- Here we demonstrate the pattern
        SUM(
            CASE o.CurrencyCode
                WHEN 'ZAR' THEN o.TotalAmount
                WHEN 'NAD' THEN o.TotalAmount          -- CMA 1:1
                WHEN 'LSL' THEN o.TotalAmount          -- CMA 1:1
                WHEN 'SZL' THEN o.TotalAmount          -- CMA 1:1
                WHEN 'BWP' THEN o.TotalAmount * 1.38
                WHEN 'USD' THEN o.TotalAmount * 18.60
                WHEN 'ZWL' THEN o.TotalAmount * 0.0038
                ELSE             o.TotalAmount          -- fallback 1:1
            END
        )                                           AS TotalZar,
        MAX(o.CreatedAt)                            AS LastOrderDate
    FROM Customers c
    INNER JOIN Orders o ON o.CustomerId = c.Id
    WHERE
        o.CreatedAt >= DATEADD(DAY, -90, GETUTCDATE())
        AND o.Status NOT IN ('Cancelled')           -- exclude cancelled orders
    GROUP BY
        c.Id, c.Name, c.Email, c.CountryCode
)
SELECT TOP 10
    CustomerId,
    Name,
    Email,
    CountryCode,
    OrderCount,
    TotalInOriginalCurrency,
    TotalZar,
    LastOrderDate,
    RANK() OVER (ORDER BY TotalZar DESC)            AS SpendRank
FROM SpendCTE
ORDER BY TotalZar DESC;
```

**Index used:** `IX_Orders_CustomerId` + `IX_Orders_CreatedAt` (filtered to last 90 days). A composite `(CreatedAt, Status) INCLUDE (CustomerId, TotalAmount, CurrencyCode)` would cover the entire query.

---

### 4.3 Index Strategy for Queries Filtering by CustomerId, Status, CreatedAt

```sql
-- ── 1. CustomerId — covering index for order listing ──────────────────────
CREATE NONCLUSTERED INDEX IX_Orders_CustomerId_CreatedAt
ON Orders (CustomerId ASC, CreatedAt DESC)
INCLUDE (Status, CurrencyCode, TotalAmount, Id);
-- Covers: GET /api/orders?customerId=X (sort by date, return list columns)
-- Type: Composite — CustomerId is the equality predicate, CreatedAt is the range/sort

-- ── 2. Status — filtered index (hot rows only) ────────────────────────────
CREATE NONCLUSTERED INDEX IX_Orders_Status_Active
ON Orders (Status ASC, CreatedAt DESC)
INCLUDE (CustomerId, CurrencyCode, TotalAmount)
WHERE Status IN ('Pending', 'Paid');
-- Covers: GET /api/orders?status=Pending (most common query)
-- Filtered: Fulfilled + Cancelled (~80% of rows) excluded — index is 5x smaller
-- Cardinality: only 2 values in filter → very selective, tight range scans

-- ── 3. CreatedAt — for date-range queries and the ZAR report ──────────────
CREATE NONCLUSTERED INDEX IX_Orders_CreatedAt
ON Orders (CreatedAt DESC)
INCLUDE (CustomerId, Status, CurrencyCode, TotalAmount);
-- Covers: GET /api/reports/orders/zar?fromDate=X&toDate=Y

-- ── 4. OutboxMessages — relay query is performance-critical ───────────────
CREATE NONCLUSTERED INDEX IX_OutboxMessages_Unprocessed
ON OutboxMessages (CreatedAt ASC)
INCLUDE (EventType, Payload, RetryCount)
WHERE ProcessedAt IS NULL AND RetryCount < 5;
-- Filtered index on unprocessed rows only — processed rows (majority) excluded
-- The relay query hits this index directly; no table scan

-- ── 5. Unique email constraint (already in EF config) ────────────────────
CREATE UNIQUE NONCLUSTERED INDEX IX_Customers_Email
ON Customers (Email ASC);

-- ── Analysis: index coverage for common queries ───────────────────────────
-- GET /orders?customerId=X&sort=createdAt → IX_Orders_CustomerId_CreatedAt (seek + range)
-- GET /orders?status=Pending              → IX_Orders_Status_Active (seek, filtered)
-- GET /orders?customerId=X&status=Paid    → IX_Orders_CustomerId_CreatedAt (seek on CustomerId)
--                                           then filter Status in-index via INCLUDE
-- GET /reports/orders/zar?fromDate=X      → IX_Orders_CreatedAt (range scan)
-- Outbox relay (ProcessedAt IS NULL)      → IX_OutboxMessages_Unprocessed (tiny filtered seek)
```

---

### 4.4 Execution Plan Analysis and Removing Key Lookups

**Scenario:** `GET /api/orders?customerId=X` produces a key lookup (RID or key lookup) because the query needs `CurrencyCode` and `TotalAmount` but the initial index only covers `CustomerId`.

**Before — causes a Key Lookup:**
```sql
CREATE NONCLUSTERED INDEX IX_Orders_CustomerId_Old
ON Orders (CustomerId);
-- Missing: CurrencyCode, TotalAmount, Status in INCLUDE
-- Execution plan shows: Index Seek on IX_Orders_CustomerId_Old → Key Lookup on PK
-- Key lookups are expensive: random I/O to the clustered index per row
```

**How to identify in execution plan:**
```sql
SET STATISTICS IO ON;
SET STATISTICS TIME ON;

SELECT o.Id, o.Status, o.CurrencyCode, o.TotalAmount, o.CreatedAt
FROM Orders o
WHERE o.CustomerId = '11111111-0000-0000-0000-000000000001'
ORDER BY o.CreatedAt DESC;

-- Look for: "Key Lookup (Clustered)" operator in the plan
-- Look for: Logical Reads > Physical Reads (indicates extra I/O)
-- Missing index hint in plan: "The Query Processor estimates that implementing the
--   following index could improve the query cost by 78%"
```

**After — covering index eliminates key lookup:**
```sql
CREATE NONCLUSTERED INDEX IX_Orders_CustomerId_Covering
ON Orders (CustomerId ASC, CreatedAt DESC)
INCLUDE (Status, CurrencyCode, TotalAmount, Id);
-- Now: Index Seek only — all columns served from the index leaf level
-- No key lookup: 0 random I/O to clustered index pages
-- Execution plan: single Index Seek operator, cost drops from ~78% to ~22%
```

**Verification:**
```sql
-- After adding covering index, run same query
-- Expected plan: Index Seek on IX_Orders_CustomerId_Covering
-- Logical Reads: drops from ~50 to ~3 per 20-row page
-- No "Key Lookup" operator in plan
```

**General key lookup elimination rule:** The `INCLUDE` columns in a nonclustered index must cover all columns in the SELECT list and WHERE clause not already in the key columns. Think of it as: key columns → WHERE/ORDER BY; INCLUDE columns → SELECT list.

---

### 4.5 Optimistic Concurrency Using RowVersion

```sql
-- The Orders table has a rowversion column (declared in EF as [Timestamp])
-- rowversion is automatically updated by SQL Server on every UPDATE to that row
-- It is NOT a datetime — it is a database-wide monotonically increasing 8-byte binary counter

-- Schema:
-- RowVersion ROWVERSION NOT NULL  (also aliased as TIMESTAMP in older T-SQL)

-- ── Pattern: Read → Validate → Update ─────────────────────────────────────

-- Step 1: Read the order and capture the current RowVersion
DECLARE @CurrentRowVersion BINARY(8);
DECLARE @OrderId UNIQUEIDENTIFIER = '...';

SELECT @CurrentRowVersion = RowVersion
FROM Orders
WHERE Id = @OrderId;

-- Step 2: Business logic (status validation, etc.)
-- ... time passes, another request may update the row ...

-- Step 3: Conditional update — only succeeds if RowVersion has not changed
UPDATE Orders
SET Status = 'Paid'
WHERE Id = @OrderId
  AND RowVersion = @CurrentRowVersion;  -- optimistic lock check

-- Step 4: Check if update actually affected a row
IF @@ROWCOUNT = 0
BEGIN
    -- Two possibilities: row was deleted, or RowVersion changed (concurrent update)
    -- In EF Core this raises DbUpdateConcurrencyException
    RAISERROR('Concurrency conflict: order was modified by another transaction.', 16, 1);
    RETURN;
END;
```

**EF Core handling:**
```csharp
// EF Core automatically adds the RowVersion to UPDATE WHERE clause
// Entity configuration: e.Property(x => x.RowVersion).IsRowVersion();
// EF translates to: UPDATE Orders SET Status=@p0 WHERE Id=@p1 AND RowVersion=@p2

try {
    await db.SaveChangesAsync(ct);
}
catch (DbUpdateConcurrencyException ex) {
    // The in-memory entity's RowVersion does not match the DB's current RowVersion
    // Options:
    // 1. Return HTTP 409 Conflict (current implementation — client must retry)
    // 2. Reload and re-apply (last-writer-wins, risky for status transitions)
    // 3. Merge (complex, domain-specific)
    return Conflict("Order was modified concurrently. Please retry.");
}
```

**Why RowVersion over application-level versioning (`int Version`):**
- SQL Server manages it automatically — no application code needed to increment
- Monotonically increasing across the entire database — globally unique "modification token"
- Cannot be set by application code — no risk of clients forging a version number
- 8 bytes vs 4 bytes for int, but the guarantee is stronger

---

### 4.6 Deadlock Scenario and Mitigation

**Scenario:** Two concurrent requests update the status of two different orders but in opposite lock acquisition order.

```
Transaction A (T1):                    Transaction B (T2):
UPDATE Orders SET Status='Paid'        UPDATE Orders SET Status='Paid'
WHERE Id = @OrderA;                    WHERE Id = @OrderB;
-- Acquires X lock on OrderA           -- Acquires X lock on OrderB

UPDATE Orders SET Status='Fulfilled'   UPDATE Orders SET Status='Fulfilled'
WHERE Id = @OrderB;  -- WAITS!         WHERE Id = @OrderA;  -- WAITS!
-- Waiting for T2 to release OrderB    -- Waiting for T1 to release OrderA

-- SQL Server deadlock detector fires after ~5 seconds
-- One transaction is chosen as deadlock victim and rolled back
-- The other completes successfully
```

**A more realistic scenario** in this system:

```
T1: CREATE ORDER for Customer A
    INSERT INTO Orders (CustomerId = A, ...)  -- X lock on new Order row
    INSERT INTO OutboxMessages (...)          -- X lock on new Outbox row
    (slow — waiting for RabbitMQ?)

T2: UPDATE CUSTOMER A email
    UPDATE Customers SET Email=... WHERE Id = A  -- X lock on Customer A row
    (then tries to query Orders for Customer A → waiting for T1's commit)
```

**Mitigations:**

**1. Consistent lock ordering** — Always acquire locks in the same order across all transactions. In this system: always lock Customer before Order, Order before LineItem. EF Core's default INSERT order follows FK hierarchy, which helps.

**2. `READ COMMITTED SNAPSHOT ISOLATION` (RCSI):**
```sql
ALTER DATABASE SadcOms SET READ_COMMITTED_SNAPSHOT ON;
-- Readers no longer block writers, writers no longer block readers
-- Readers see the last committed version of rows (from tempdb version store)
-- Eliminates most read-write deadlocks at the cost of tempdb space
```
This is the **recommended setting** for OLTP workloads on SQL Server and Azure SQL.

**3. Keep transactions short** — The API commit is: INSERT Order + INSERT OutboxMessage + SaveChanges. No external calls inside the transaction. The outbox pattern is key here — publishing to RabbitMQ is outside the transaction.

**4. Retry on deadlock** — EF Core's `EnableRetryOnFailure(5)` already retries on SQL error 1205 (deadlock victim):
```csharp
opts.UseSqlServer(connectionString, sql => {
    sql.EnableRetryOnFailure(
        maxRetryCount: 5,
        maxRetryDelay: TimeSpan.FromSeconds(5),
        errorNumbersToAdd: null);  // includes 1205 by default
});
```

**5. Deadlock monitoring:**
```sql
-- Enable trace flag for deadlock graph capture
DBCC TRACEON(1222, -1);  -- or use Extended Events

-- Query the system health session for deadlock graphs
SELECT xdr.value('@timestamp', 'datetime2') AS DeadlockTime,
       xdr.query('.') AS DeadlockGraph
FROM (
    SELECT CAST(target_data AS XML) AS target_data
    FROM sys.dm_xe_session_targets t
    JOIN sys.dm_xe_sessions s ON s.address = t.event_session_address
    WHERE s.name = 'system_health' AND t.target_name = 'ring_buffer'
) AS Data
CROSS APPLY target_data.nodes('//RingBufferTarget/event[@name="xml_deadlock_report"]') AS XEventData(xdr)
ORDER BY DeadlockTime DESC;
```

---

### 4.7 Window Function Example (Running Totals per Customer)

```sql
-- Running order total per customer, ordered by order date
-- Shows cumulative spend and spend as % of customer's total
-- Useful for customer lifetime value analysis and POPIA retention decisions

WITH CustomerOrders AS (
    SELECT
        o.Id                    AS OrderId,
        o.CustomerId,
        c.Name                  AS CustomerName,
        c.CountryCode,
        o.CurrencyCode,
        o.TotalAmount,
        o.Status,
        o.CreatedAt,
        -- Row number within each customer's orders (chronological)
        ROW_NUMBER() OVER (
            PARTITION BY o.CustomerId
            ORDER BY o.CreatedAt ASC
        )                       AS OrderSequence,
        -- Running total of TotalAmount per customer (chronological)
        SUM(o.TotalAmount) OVER (
            PARTITION BY o.CustomerId
            ORDER BY o.CreatedAt ASC
            ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
        )                       AS RunningTotal,
        -- Customer's lifetime total (for percentage calculation)
        SUM(o.TotalAmount) OVER (
            PARTITION BY o.CustomerId
        )                       AS CustomerLifetimeTotal,
        -- Moving average of last 3 orders
        AVG(o.TotalAmount) OVER (
            PARTITION BY o.CustomerId
            ORDER BY o.CreatedAt ASC
            ROWS BETWEEN 2 PRECEDING AND CURRENT ROW
        )                       AS MovingAvg3Orders,
        -- Rank within customer (most expensive order = 1)
        DENSE_RANK() OVER (
            PARTITION BY o.CustomerId
            ORDER BY o.TotalAmount DESC
        )                       AS OrderValueRank
    FROM Orders o
    INNER JOIN Customers c ON c.Id = o.CustomerId
    WHERE o.Status NOT IN ('Cancelled')
)
SELECT
    OrderId,
    CustomerName,
    CountryCode,
    CurrencyCode,
    TotalAmount,
    OrderSequence,
    RunningTotal,
    CustomerLifetimeTotal,
    CAST(
        (TotalAmount / NULLIF(CustomerLifetimeTotal, 0)) * 100
        AS DECIMAL(5,2)
    )                           AS PctOfLifetimeSpend,
    MovingAvg3Orders,
    OrderValueRank,
    CreatedAt
FROM CustomerOrders
ORDER BY CustomerName ASC, CreatedAt ASC;
```

**Notes on window functions used:**
- `ROW_NUMBER() OVER (PARTITION BY ... ORDER BY ...)` — dense sequential numbering per customer
- `SUM(...) OVER (PARTITION BY ... ORDER BY ... ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)` — running total. `ROWS` frame is more efficient than `RANGE` for this use case
- `SUM(...) OVER (PARTITION BY ...)` — no ORDER BY = aggregate over entire partition (lifetime total)
- `AVG(...) OVER (... ROWS BETWEEN 2 PRECEDING AND CURRENT ROW)` — sliding window of last 3 rows
- `DENSE_RANK()` — rank with no gaps (vs `RANK()` which has gaps on ties)

---

### 4.8 Partitioning Strategy for Large Datasets

**Scenario:** The `Orders` table grows to 500M+ rows over 5 years. Queries filter heavily on `CreatedAt`. Full table scans become impractical.

```sql
-- ── Step 1: Create partition function (monthly ranges) ────────────────────
CREATE PARTITION FUNCTION pf_OrdersByMonth (DATETIME2)
AS RANGE RIGHT FOR VALUES (
    '2024-01-01', '2024-02-01', '2024-03-01', '2024-04-01',
    '2024-05-01', '2024-06-01', '2024-07-01', '2024-08-01',
    '2024-09-01', '2024-10-01', '2024-11-01', '2024-12-01',
    '2025-01-01' -- add new boundary each month via ALTER PARTITION FUNCTION
);
-- RANGE RIGHT: boundary value belongs to the RIGHT (newer) partition
-- '2024-01-01' → rows WHERE CreatedAt >= '2024-01-01' AND < '2024-02-01'

-- ── Step 2: Create partition scheme ───────────────────────────────────────
-- Each partition maps to a filegroup (can be separate files/disks for I/O parallelism)
CREATE PARTITION SCHEME ps_OrdersByMonth
AS PARTITION pf_OrdersByMonth
TO (
    [ARCHIVE_2023],   -- oldest data on slower/cheaper storage
    [PRIMARY],        -- 2024-01
    [PRIMARY],        -- 2024-02
    -- ... one per boundary ...
    [PRIMARY]         -- current month always on PRIMARY
);

-- ── Step 3: Create partitioned Orders table ───────────────────────────────
CREATE TABLE Orders (
    Id              UNIQUEIDENTIFIER    NOT NULL,
    CustomerId      UNIQUEIDENTIFIER    NOT NULL,
    Status          NVARCHAR(20)        NOT NULL,
    CreatedAt       DATETIME2(7)        NOT NULL,
    CurrencyCode    NVARCHAR(3)         NOT NULL,
    TotalAmount     DECIMAL(18,4)       NOT NULL,
    RowVersion      ROWVERSION          NOT NULL,

    CONSTRAINT PK_Orders PRIMARY KEY CLUSTERED (Id, CreatedAt)
    -- Note: partition key MUST be in the PK for partitioned tables
    ON ps_OrdersByMonth (CreatedAt)
) ON ps_OrdersByMonth (CreatedAt);

-- ── Step 4: Partition-aligned index ───────────────────────────────────────
CREATE NONCLUSTERED INDEX IX_Orders_CustomerId_Partitioned
ON Orders (CustomerId ASC, CreatedAt DESC)
INCLUDE (Status, CurrencyCode, TotalAmount)
ON ps_OrdersByMonth (CreatedAt);   -- index is partition-aligned

-- ── Step 5: Monthly maintenance — add new partition ───────────────────────
-- Run on the 1st of each month (SQL Agent job)
ALTER PARTITION SCHEME ps_OrdersByMonth NEXT USED [PRIMARY];
ALTER PARTITION FUNCTION pf_OrdersByMonth()
    SPLIT RANGE ('2025-02-01');

-- ── Step 6: Archive old partitions (partition switching — O(1) operation) ─
-- Move Jan 2023 partition to archive table (metadata-only operation, no data copy)
ALTER TABLE Orders
SWITCH PARTITION 1    -- partition number for Jan 2023
TO OrdersArchive PARTITION 1;

-- ── Query benefits ────────────────────────────────────────────────────────
-- Query with CreatedAt range → partition elimination
-- SQL Server only scans relevant monthly partitions
EXPLAIN:
SELECT * FROM Orders
WHERE CreatedAt BETWEEN '2024-10-01' AND '2024-10-31';
-- Partition elimination: only partition 10 (October 2024) is scanned
-- Instead of full 500M row scan → ~4M row scan

-- ── Check partition row counts ─────────────────────────────────────────────
SELECT
    p.partition_number,
    p.rows,
    rv.value AS BoundaryValue
FROM sys.partitions p
JOIN sys.indexes i ON i.object_id = p.object_id AND i.index_id = p.index_id
JOIN sys.partition_schemes ps ON ps.data_space_id = i.data_space_id
JOIN sys.partition_functions pf ON pf.function_id = ps.function_id
LEFT JOIN sys.partition_range_values rv
    ON rv.function_id = pf.function_id AND rv.boundary_id = p.partition_number
WHERE OBJECT_NAME(p.object_id) = 'Orders'
  AND i.index_id <= 1
ORDER BY p.partition_number;
```

**Why monthly (not yearly):** At 50k orders/min, one year = 26 billion rows/year. Monthly partitions keep each partition at ~2 billion rows, which is manageable for index rebuilds and statistics updates.

**Quarterly alternative:** For lower-volume systems or simpler maintenance, quarterly partitions reduce the number of boundary values.

---

### 4.9 Outbox Pattern Database Design

```sql
-- ── Complete OutboxMessages table design ──────────────────────────────────

CREATE TABLE OutboxMessages (
    Id              UNIQUEIDENTIFIER    NOT NULL DEFAULT NEWSEQUENTIALID(),
    EventType       NVARCHAR(200)       NOT NULL,
    Payload         NVARCHAR(MAX)       NOT NULL,   -- JSON
    CreatedAt       DATETIME2(7)        NOT NULL DEFAULT SYSUTCDATETIME(),
    ProcessedAt     DATETIME2(7)        NULL,        -- NULL = unprocessed
    RetryCount      INT                 NOT NULL DEFAULT 0,
    Error           NVARCHAR(MAX)       NULL,        -- last error message
    -- Correlation for tracing
    CorrelationId   NVARCHAR(128)       NULL,

    CONSTRAINT PK_OutboxMessages PRIMARY KEY CLUSTERED (Id)
);

-- ── Relay query index (critical path) ─────────────────────────────────────
-- Only unprocessed, retryable messages — this is the hot query
CREATE NONCLUSTERED INDEX IX_OutboxMessages_Unprocessed
ON OutboxMessages (CreatedAt ASC)
INCLUDE (EventType, Payload, RetryCount, CorrelationId)
WHERE ProcessedAt IS NULL AND RetryCount < 5;
-- Filtered index: only unprocessed rows (typically a tiny fraction of total rows)
-- As messages are processed, they fall out of this index
-- No need to ever rebuild; selectivity increases over time

-- ── Cleanup index ─────────────────────────────────────────────────────────
CREATE NONCLUSTERED INDEX IX_OutboxMessages_ProcessedAt
ON OutboxMessages (ProcessedAt ASC)
WHERE ProcessedAt IS NOT NULL;
-- Used by the cleanup job: DELETE WHERE ProcessedAt < 30 days ago

-- ── Relay procedure (used by OutboxRelayService) ──────────────────────────
CREATE OR ALTER PROCEDURE sp_GetAndLockOutboxBatch
    @BatchSize INT = 20
AS
BEGIN
    SET NOCOUNT ON;

    -- Use UPDLOCK + READPAST to allow multiple relay instances without
    -- competing on the same rows (each instance skips locked rows)
    SELECT TOP (@BatchSize)
        Id, EventType, Payload, RetryCount, CorrelationId
    FROM OutboxMessages WITH (UPDLOCK, ROWLOCK, READPAST)
    WHERE ProcessedAt IS NULL
      AND RetryCount < 5
    ORDER BY CreatedAt ASC;
END;
-- UPDLOCK: promotes to update lock (prevents another relay from reading same row)
-- ROWLOCK: row-level granularity (not page/table lock)
-- READPAST: skip rows that are already locked (another relay instance has them)

-- ── Mark processed ─────────────────────────────────────────────────────────
UPDATE OutboxMessages
SET ProcessedAt = SYSUTCDATETIME(),
    Error = NULL
WHERE Id IN (SELECT value FROM STRING_SPLIT(@ProcessedIds, ','));

-- ── Mark failed ────────────────────────────────────────────────────────────
UPDATE OutboxMessages
SET RetryCount = RetryCount + 1,
    Error = @ErrorMessage
WHERE Id = @MessageId;

-- ── Cleanup (run daily via SQL Agent) ─────────────────────────────────────
DELETE FROM OutboxMessages
WHERE ProcessedAt IS NOT NULL
  AND ProcessedAt < DATEADD(DAY, -30, SYSUTCDATETIME());
-- Run in batches to avoid log bloat:
WHILE @@ROWCOUNT > 0
BEGIN
    DELETE TOP (1000) FROM OutboxMessages
    WHERE ProcessedAt IS NOT NULL
      AND ProcessedAt < DATEADD(DAY, -30, SYSUTCDATETIME());
END;
```

**Design decisions:**
- `NEWSEQUENTIALID()` as default for `Id` — avoids page splits on the clustered index (vs `NEWID()` which causes ~50% page fragmentation)
- `NVARCHAR(MAX)` for Payload — EF Core serialises `OrderCreatedEvent` as JSON; max size is typically < 1KB but the column allows for larger payloads
- `RetryCount < 5` in the filtered index definition — messages that exhaust retries (RetryCount = 5) are silently excluded from the relay query, effectively dead-lettering them in the DB. An alert should fire when any row hits RetryCount = 5.

---

### 4.10 Stored Procedure Example for a Transaction Report

```sql
-- ── Stored procedure: SADC Transaction Summary Report ─────────────────────
-- Returns period summary + per-currency breakdown + top customers
-- Used by the finance team for monthly reconciliation

CREATE OR ALTER PROCEDURE sp_TransactionSummaryReport
    @FromDate       DATETIME2   = NULL,
    @ToDate         DATETIME2   = NULL,
    @CountryCode    NCHAR(2)    = NULL,   -- filter to a specific SADC country
    @IncludeCancelled BIT       = 0
AS
BEGIN
    SET NOCOUNT ON;
    SET TRANSACTION ISOLATION LEVEL READ COMMITTED;  -- consistent reads, no dirty reads

    -- Default to last 30 days if no dates supplied
    SET @FromDate = ISNULL(@FromDate, DATEADD(DAY, -30, SYSUTCDATETIME()));
    SET @ToDate   = ISNULL(@ToDate,   SYSUTCDATETIME());

    -- ── Result Set 1: Period Header ────────────────────────────────────────
    SELECT
        @FromDate                                   AS PeriodFrom,
        @ToDate                                     AS PeriodTo,
        DATEDIFF(DAY, @FromDate, @ToDate)           AS PeriodDays,
        @CountryCode                                AS CountryFilter,
        @IncludeCancelled                           AS IncludesCancelled;

    -- ── Result Set 2: Order Volume & Value Summary ─────────────────────────
    SELECT
        COUNT(*)                                    AS TotalOrders,
        COUNT(DISTINCT o.CustomerId)                AS UniqueCustomers,
        SUM(CASE WHEN o.Status = 'Pending'   THEN 1 ELSE 0 END)  AS PendingCount,
        SUM(CASE WHEN o.Status = 'Paid'      THEN 1 ELSE 0 END)  AS PaidCount,
        SUM(CASE WHEN o.Status = 'Fulfilled' THEN 1 ELSE 0 END)  AS FulfilledCount,
        SUM(CASE WHEN o.Status = 'Cancelled' THEN 1 ELSE 0 END)  AS CancelledCount,
        -- Exclude cancelled from financial totals
        SUM(CASE WHEN o.Status != 'Cancelled' THEN o.TotalAmount ELSE 0 END)
                                                    AS GrossOrderValue,
        AVG(CASE WHEN o.Status != 'Cancelled' THEN o.TotalAmount ELSE NULL END)
                                                    AS AverageOrderValue,
        MAX(CASE WHEN o.Status != 'Cancelled' THEN o.TotalAmount ELSE NULL END)
                                                    AS LargestOrderValue,
        MIN(CASE WHEN o.Status != 'Cancelled' THEN o.TotalAmount ELSE NULL END)
                                                    AS SmallestOrderValue
    FROM Orders o
    INNER JOIN Customers c ON c.Id = o.CustomerId
    WHERE
        o.CreatedAt BETWEEN @FromDate AND @ToDate
        AND (@CountryCode IS NULL OR c.CountryCode = @CountryCode)
        AND (@IncludeCancelled = 1 OR o.Status != 'Cancelled');

    -- ── Result Set 3: Breakdown by Currency ──────────────────────────────
    SELECT
        o.CurrencyCode,
        COUNT(*)                                    AS OrderCount,
        SUM(o.TotalAmount)                          AS TotalAmount,
        AVG(o.TotalAmount)                          AS AvgAmount,
        COUNT(DISTINCT o.CustomerId)                AS UniqueCustomers,
        -- Approximate ZAR equivalent (hard-coded rates for SP; prod would JOIN to fx_rates table)
        SUM(o.TotalAmount) * (
            CASE o.CurrencyCode
                WHEN 'ZAR' THEN 1.0000
                WHEN 'NAD' THEN 1.0000
                WHEN 'LSL' THEN 1.0000
                WHEN 'SZL' THEN 1.0000
                WHEN 'BWP' THEN 1.3800
                WHEN 'USD' THEN 18.600
                WHEN 'ZWL' THEN 0.0038
                ELSE             1.0000
            END
        )                                           AS ApproxZarEquivalent
    FROM Orders o
    INNER JOIN Customers c ON c.Id = o.CustomerId
    WHERE
        o.CreatedAt BETWEEN @FromDate AND @ToDate
        AND (@CountryCode IS NULL OR c.CountryCode = @CountryCode)
        AND (@IncludeCancelled = 1 OR o.Status != 'Cancelled')
    GROUP BY o.CurrencyCode
    ORDER BY ApproxZarEquivalent DESC;

    -- ── Result Set 4: Breakdown by SADC Country ───────────────────────────
    SELECT
        c.CountryCode,
        COUNT(DISTINCT c.Id)                        AS CustomerCount,
        COUNT(o.Id)                                 AS OrderCount,
        SUM(CASE WHEN o.Status != 'Cancelled' THEN o.TotalAmount ELSE 0 END)
                                                    AS TotalOrderValue,
        -- Most used currency in this country
        (
            SELECT TOP 1 o2.CurrencyCode
            FROM Orders o2
            INNER JOIN Customers c2 ON c2.Id = o2.CustomerId
            WHERE c2.CountryCode = c.CountryCode
              AND o2.CreatedAt BETWEEN @FromDate AND @ToDate
            GROUP BY o2.CurrencyCode
            ORDER BY COUNT(*) DESC
        )                                           AS PrimaryCurrency
    FROM Customers c
    LEFT JOIN Orders o ON o.CustomerId = c.Id
        AND o.CreatedAt BETWEEN @FromDate AND @ToDate
        AND (@IncludeCancelled = 1 OR o.Status != 'Cancelled')
    WHERE @CountryCode IS NULL OR c.CountryCode = @CountryCode
    GROUP BY c.CountryCode
    ORDER BY TotalOrderValue DESC;

    -- ── Result Set 5: Top 10 Customers by Order Value ─────────────────────
    SELECT TOP 10
        c.Id                                        AS CustomerId,
        c.Name,
        c.CountryCode,
        COUNT(o.Id)                                 AS OrderCount,
        SUM(o.TotalAmount)                          AS TotalSpend,
        MAX(o.TotalAmount)                          AS LargestOrder,
        MAX(o.CreatedAt)                            AS LastOrderDate,
        -- Days since last order (recency metric)
        DATEDIFF(DAY, MAX(o.CreatedAt), SYSUTCDATETIME())
                                                    AS DaysSinceLastOrder
    FROM Customers c
    INNER JOIN Orders o ON o.CustomerId = c.Id
    WHERE
        o.CreatedAt BETWEEN @FromDate AND @ToDate
        AND (@CountryCode IS NULL OR c.CountryCode = @CountryCode)
        AND o.Status != 'Cancelled'
    GROUP BY c.Id, c.Name, c.CountryCode
    ORDER BY TotalSpend DESC;

    -- ── Result Set 6: Daily Order Volume (for trend chart) ────────────────
    SELECT
        CAST(o.CreatedAt AS DATE)                   AS OrderDate,
        COUNT(*)                                    AS DailyOrderCount,
        SUM(o.TotalAmount)                          AS DailyOrderValue,
        COUNT(DISTINCT o.CustomerId)                AS DailyUniqueCustomers
    FROM Orders o
    INNER JOIN Customers c ON c.Id = o.CustomerId
    WHERE
        o.CreatedAt BETWEEN @FromDate AND @ToDate
        AND (@CountryCode IS NULL OR c.CountryCode = @CountryCode)
        AND (@IncludeCancelled = 1 OR o.Status != 'Cancelled')
    GROUP BY CAST(o.CreatedAt AS DATE)
    ORDER BY OrderDate ASC;

END;
GO

-- ── Usage examples ────────────────────────────────────────────────────────

-- Last 30 days, all SADC countries
EXEC sp_TransactionSummaryReport;

-- Specific date range, South Africa only
EXEC sp_TransactionSummaryReport
    @FromDate    = '2024-10-01',
    @ToDate      = '2024-10-31',
    @CountryCode = 'ZA';

-- Include cancelled orders in the summary
EXEC sp_TransactionSummaryReport
    @FromDate         = '2024-01-01',
    @IncludeCancelled = 1;
```

---

## 5. Assumptions & Trade-offs

| # | Area | Assumption / Trade-off | Impact |
|---|---|---|---|
| 1 | Auth | Microsoft Entra integration mocked. Structure (`IAuthorizationService`, role constants) is in place to add in 1 day. | No production security in this build |
| 2 | FX rates | Hard-coded mocked rates. `IFxProvider` interface allows swap to real provider without controller changes. | Rates are approximations, not live |
| 3 | FX caching | Per-instance `IMemoryCache`. At scale, switch to Redis to avoid different API instances returning different rates within the same 1h window. | Acceptable for demo; production needs Redis |
| 4 | Outbox relay | Runs inside the API process. Simpler deployment, but if the API is killed, relay stops. Production: extract to dedicated service or use `IHostedService` with graceful shutdown. | Relay and API share fate |
| 5 | EF InMemory in tests | Does not support `rowversion`, transactions, or all SQL Server constraint types. Controller tests pass for business logic but are not a substitute for full integration tests. | Some edge cases not tested |
| 6 | RabbitMQ retry | Simple requeue-with-delay. Production: use DLX + TTL queue for proper delayed retry without blocking the consumer. | Simple implementation; retry delays block the channel |
| 7 | Idempotency keys | Stored in SQL Server (simple, durable). High-throughput systems would prefer Redis with TTL for O(1) lookup without DB load. | DB read on every POST/PUT with a key |
| 8 | Pagination | OFFSET/FETCH. Simple but degrades at deep pages. For APIs over 10k rows, use keyset pagination. | Performance degrades at page 1000+ |
| 9 | Currency/country validation | Based on static SADC map (compile-time). If SADC membership or CMA composition changes, a code deploy is required. An alternative is a DB-backed reference table with an admin UI. | Requires deploy for currency rule changes |
| 10 | Worker isolation | The Worker project has its own `Program.cs` and connection to RabbitMQ but does not share EF Core models. In production it would call back to the API via HTTP (authenticated) to update order status, rather than writing to the DB directly. | Current design has tighter coupling |
| 11 | POPIA | Compliance guidance is documented; enforcement (data masking, audit logs, DSAR endpoint, scheduled cleanup) is not fully implemented in code. | Not production-ready for PII compliance |
| 12 | SQL Server migration | `InitialCreate` migration is hand-written (not EF-generated) to demonstrate explicit control. In a team setting, always use `dotnet ef migrations add` to generate migrations and review the generated code. | Hand-written migration could drift from model |
