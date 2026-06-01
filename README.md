# SADC Order Management System

A senior-level full-stack implementation of a SADC-regional Order Management System built with **ASP.NET Core 8**, **EF Core**, **RabbitMQ**, and **React + TypeScript**.

---

## Architecture Overview

```
┌─────────────────────────────────────────────────────────────────────┐
│                         Docker Compose                               │
│                                                                      │
│  ┌──────────────┐    ┌───────────────────┐    ┌──────────────────┐  │
│  │  React + TS  │───▶│  ASP.NET Core 8   │───▶│   SQL Server     │  │
│  │  (Vite/SPA)  │    │  REST API         │    │   (EF Core CF)   │  │
│  └──────────────┘    │                   │    └──────────────────┘  │
│                       │  ┌─────────────┐ │                          │
│                       │  │Outbox Relay │ │    ┌──────────────────┐  │
│                       │  │(BG Service) │─┼───▶│    RabbitMQ      │  │
│                       │  └─────────────┘ │    │  (Topic Exchange)│  │
│                       └───────────────────┘    └────────┬─────────┘  │
│                                                         │            │
│                       ┌─────────────────────────────────┘            │
│                       ▼                                              │
│                  ┌──────────────┐                                    │
│                  │  Worker Svc  │  Consumes OrderCreated             │
│                  │  (Consumer)  │  Simulates fulfillment             │
│                  └──────────────┘                                    │
└─────────────────────────────────────────────────────────────────────┘
```

### Key Design Decisions

| Concern | Choice | Rationale |
|---|---|---|
| Outbox Pattern | DB outbox table + relay BG service | Atomically saves order + event in one transaction. No dual-write race condition. |
| Idempotency | `Idempotency-Key` header + DB record | POST/PUT safe to retry from clients without side effects |
| Optimistic Concurrency | `RowVersion` on `Order` | Prevents lost updates when status transitions race |
| FX Caching | `IMemoryCache`, 1h TTL | Avoids hitting FX provider on every request; CMA currencies always 1:1 |
| Validation Layer | FluentValidation | Separates validation from controllers; testable independently |
| Status Transitions | Enum + static FSM map | Single source of truth; easy to extend |
| Currency/Country | Static SADC map | No external dependency for regional rules; fast lookup |

---

## Project Structure

```
sadc-oms/
├── API/                        # ASP.NET Core 8 REST API
│   ├── Controllers/
│   │   ├── CustomersController.cs
│   │   ├── OrdersController.cs
│   │   └── ReportsController.cs
│   ├── Data/
│   │   ├── AppDbContext.cs
│   │   └── Migrations/
│   ├── Messaging/
│   │   └── RabbitMqPublisher.cs    # Publisher + OutboxRelayService
│   ├── Middleware/
│   │   └── IdempotencyMiddleware.cs # + CorrelationIdMiddleware
│   ├── Models/
│   │   ├── Entities.cs             # Customer, Order, OrderLineItem, OutboxMessage
│   │   ├── DTOs.cs                 # Request/response records
│   │   └── SadcRegionalData.cs     # Country/currency map + FSM transitions
│   ├── Services/
│   │   └── FxProvider.cs           # Mocked FX with IMemoryCache
│   ├── Validators/
│   │   └── RequestValidators.cs
│   └── Program.cs
│
├── Worker/                     # .NET Worker Service
│   └── Consumers/
│       └── OrderCreatedConsumer.cs # Manual-ack + exponential retry
│
├── Web/                        # React + TypeScript (Vite)
│   └── src/
│       ├── api/client.ts           # Typed fetch wrapper
│       ├── components/shared.tsx   # Reusable UI primitives
│       ├── hooks/useAsync.ts       # useAsync + useMutation
│       ├── pages/                  # CustomerList, CreateCustomer,
│       │                           # OrderList, CreateOrder, OrderDetail,
│       │                           # ZarReport
│       └── types/index.ts          # Domain types + SADC reference data
│
├── Tests/
│   └── API.Tests/
│       ├── Controllers/ControllerTests.cs
│       ├── Domain/SadcRegionalDataTests.cs
│       ├── Domain/OrderStatusTransitionTests.cs
│       ├── Domain/OrderTotalCalculationTests.cs
│       ├── Services/FxProviderTests.cs
│       └── Validators/ValidatorTests.cs
│
├── docs/
│   └── SADC-OMS.postman_collection.json
├── .github/workflows/ci.yml
├── docker-compose.yml
└── SadcOms.sln
```

---

## Quick Start

### Prerequisites
- Docker + Docker Compose
- OR: .NET 8 SDK, Node 20, SQL Server, RabbitMQ

### With Docker Compose (recommended)

```bash
# Clone and start everything
docker compose up --build

# API + Swagger:  https://localhost:64425/
# React Web:      http://localhost:5173/
# RabbitMQ Mgmt:  http://localhost:15672  (sadc / sadc@2026)
```

### Without Docker

```bash
# 1. Start SQL Server and RabbitMQ (or use Docker just for infra)
docker compose up sqlserver rabbitmq -d

# 2. Run the API
cd API
dotnet run

# 3. Run the Worker (separate terminal)
cd Worker
dotnet run

# 4. Run the frontend
cd Web
npm install && npm run dev   # http://localhost:5173
```

---

## SADC Regional Validation

### Country → Currency Map

| Country | Code | Currency | Notes |
|---|---|---|---|
| South Africa | ZA | ZAR | CMA anchor currency |
| Botswana | BW | BWP | |
| Zimbabwe | ZW | ZWL, USD, ZAR | Multi-currency due to hyperinflation |
| Namibia | NA | NAD, ZAR | **CMA member** — NAD pegged 1:1 to ZAR |
| Lesotho | LS | LSL, ZAR | **CMA member** — LSL pegged 1:1 to ZAR |
| Eswatini | SZ | SZL, ZAR | **CMA member** — SZL pegged 1:1 to ZAR |
| Mozambique | MZ | MZN | |
| Zambia | ZM | ZMW | |
| Malawi | MW | MWK | |
| Tanzania | TZ | TZS | |
| + 7 more SADC members | … | … | |

**CMA (Common Monetary Area):** NA, LS, SZ are members of the Rand Monetary Area. ZAR is legal tender alongside local currencies. Local currencies (NAD, LSL, SZL) are pegged 1:1 to ZAR and freely exchangeable.

---

## Order Lifecycle (State Machine)

```
              ┌──────────┐
    Create ──▶│  Pending │──── Cancel ────▶┌───────────┐
              └────┬─────┘                 │ Cancelled │ (terminal)
                   │ Pay                   └───────────┘
                   ▼
              ┌──────────┐
              │   Paid   │──── Cancel ────▶┌───────────┐
              └────┬─────┘                 │ Cancelled │
                   │ Fulfill
                   ▼
              ┌───────────┐
              │ Fulfilled │  (terminal)
              └───────────┘
```

Attempting an invalid transition (e.g. `Pending → Fulfilled`) returns `HTTP 400` with the allowed transitions listed.

---

## API Reference

### Customers
| Method | Path | Description |
|---|---|---|
| POST | `/api/customers` | Create customer |
| GET | `/api/customers/{id}` | Get by ID |
| GET | `/api/customers?search=&page=&pageSize=` | List with search + pagination |

### Orders
| Method | Path | Description |
|---|---|---|
| POST | `/api/orders` | Create order |
| GET | `/api/orders/{id}` | Get by ID with line items |
| GET | `/api/orders?customerId=&status=&page=&pageSize=&sort=` | List with filters |
| PUT | `/api/orders/{id}/status` | Transition status |

### Reports
| Method | Path | Description |
|---|---|---|
| GET | `/api/reports/orders/zar` | All orders converted to ZAR |
| GET | `/api/reports/fx-rates` | Current FX rates (mocked, cached 1h) |

### Idempotency
All `POST` and `PUT` requests support the `Idempotency-Key` header (UUID string). Sending the same key twice returns the first response without re-executing. Keys are stored for 24 hours.

### Pagination
All list endpoints support `page` (1-based) and `pageSize` (max 100). Responses include `totalCount`, `totalPages`, `page`, `pageSize`.

---

## Outbox Pattern

Reliable event publishing is implemented via the **transactional outbox pattern**:

1. `OrdersController.Create` calls `publisher.EnqueueAsync(event)` — this adds an `OutboxMessage` row to the same `AppDbContext` unit of work.
2. `db.SaveChangesAsync()` commits **both** the `Order` and `OutboxMessage` atomically. No dual-write.
3. `OutboxRelayService` (hosted background service in the API) polls every 5 seconds, reads unprocessed outbox rows, publishes to RabbitMQ, and marks them `ProcessedAt`.
4. Retries: up to 5 attempts with error tracking. Messages that exhaust retries are left with `ProcessedAt = null` and `RetryCount = 5` for dead-letter inspection.

This pattern guarantees **at-least-once delivery** without distributed transactions.

---

## FX Conversion

- Provider: `MockedFxProvider` — hard-coded SADC rates representative of Q1 2024.
- Caching: `IMemoryCache` with 1-hour absolute expiration per currency pair.
- Rounding: `Math.Round(amount * rate, 2, MidpointRounding.AwayFromZero)` — ROUND_HALF_UP to 2 decimal places, standard financial convention.
- CMA currencies (NAD, LSL, SZL) always return rate `1.0000` (pegged to ZAR).
- Endpoint: `GET /api/reports/orders/zar` aggregates all orders and sums `GrandTotalZar`.

In production, replace `MockedFxProvider` with a real feed (e.g. Open Exchange Rates, SARB API) implementing the same `IFxProvider` interface. Cache TTL is configurable.

---

## Testing Approach

### Layers tested

| Layer | Framework | Approach |
|---|---|---|
| Domain logic | xUnit + FluentAssertions | Pure unit tests — no I/O, no setup. Tests the SADC FSM, total calculation, regional rules. |
| Validators | FluentValidation.TestHelper | Validates each rule in isolation. |
| Service layer | xUnit + Moq + MemoryCache | Tests FX rounding, caching, and fallback behaviour. |
| Controller layer | xUnit + EF InMemory | Tests HTTP semantics (status codes, response shape) without real DB or network. |
| Integration (CI) | GitHub Actions + SQL Server | Runs full test suite against a real SQL Server container on every push. |

### Running tests

```bash
# All tests
dotnet test SadcOms.sln

# With coverage
dotnet test SadcOms.sln \
  --collect:"XPlat Code Coverage" \
  /p:CoverletOutputFormat=cobertura

# Single class
dotnet test --filter "FullyQualifiedName~SadcRegionalDataTests"
```

### What is NOT tested (and why)
- **HTTP middleware** (idempotency, correlation IDs): these require `WebApplicationFactory` with a real DB. Omitted for brevity; structure is in place to add them.
- **Worker consumers**: integration-tested manually against a live RabbitMQ; unit-testable by injecting a mock `IConnectionFactory`.

---

## EF Core Migrations Strategy

### Commands

```bash
# Add a new migration
dotnet ef migrations add <MigrationName> --project API/API.csproj

# Apply to local DB
dotnet ef database update --project API/API.csproj

# Generate SQL script (for DBA review / zero-downtime deploy)
dotnet ef migrations script --idempotent -o migrations.sql --project API/API.csproj

# List applied migrations
dotnet ef migrations list --project API/API.csproj

# Rollback one step
dotnet ef database update <PreviousMigrationName> --project API/API.csproj
```

### Migration history (planned evolution)

| Migration | Purpose |
|---|---|
| `InitialCreate` | Customers, Orders, OrderLineItems, OutboxMessages, IdempotencyRecords + all indexes |
| `AddOrderRowVersion` | Adds `RowVersion` column for optimistic concurrency (included in InitialCreate) |
| `AddOutbox` | OutboxMessage table (included in InitialCreate) |

### Zero-downtime deployment approach

1. **Expand** — add nullable columns or new tables first; deploy new code that can read both old and new schema.
2. **Migrate** — run `dotnet ef database update` (or apply `migrations.sql` via DBA).
3. **Contract** — remove old columns in a subsequent migration once old code is retired.

Always test with `--idempotent` script so migrations are re-runnable. In CI, migrations are validated via `ef migrations list --no-connect` (compile-only check). Full apply runs in a staging environment before production.

### Rollback strategy

For backward-compatible changes: revert app code, leave schema. For destructive changes: restore from DB backup (point-in-time restore on SQL Azure) or run a compensating migration.

---

## Observability

- **Structured logging**: Serilog with `{CorrelationId}` enriched on every log line.
- **Correlation IDs**: `CorrelationIdMiddleware` reads `X-Correlation-ID` header (or generates one) and propagates it through log context and response headers.
- **Request logging**: `UseSerilogRequestLogging` logs method, path, status, and elapsed time.
- **Outbox relay logs**: info on successful relay, warning on retry, error on failure.
- Production extension points: add `Serilog.Sinks.OpenTelemetry` for traces, `prometheus-net.AspNetCore` for metrics. Structure is in place.

---

## Assumptions & Trade-offs

| Item | Decision |
|---|---|
| Auth | Mocked (no Microsoft Entra). Add `AddAuthentication().AddJwtBearer()` to `Program.cs` in production. |
| FX rates | Hard-coded mocked values. Swap `MockedFxProvider` for a real `IFxProvider` implementation. |
| Outbox relay | Runs in the API process for simplicity. In production, extract to a dedicated service for independent scaling. |
| Worker retry | Simple requeue with delay. Production would use RabbitMQ dead-letter exchanges (DLX) + TTL queues. |
| EF InMemory in tests | Used for controller tests. Does not emulate all SQL Server behaviour (no transactions, no rowversion). For complete accuracy, use `Testcontainers.MsSql`. |
| Idempotency store | DB table — simple and durable. Redis is faster for high-throughput scenarios. |
| `pageSize` cap | Hard-capped at 100 server-side regardless of client request. |
| TotalAmount | Always recalculated server-side on order creation; client value is ignored. |
| Currency codes | Validated by the SADC map, not against a full ISO 4217 list. Sufficient for regional scope. |
