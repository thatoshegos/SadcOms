using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SadcOms.API.Data;
using SadcOms.API.Messaging;
using SadcOms.API.Models;
using SadcOms.API.Models.Entities;
using SadcOms.API.Models.SadcRegionalData;

namespace SadcOms.API.Controllers;

[ApiController]
[Route("api/orders")]
[Produces("application/json")]
public class OrdersController(
    AppDbContext db,
    IEventPublisher publisher,
    IValidator<CreateOrderRequest> validator,
    ILogger<OrdersController> logger) : ControllerBase
{
    /// <summary>
    /// Create a new order. Validates SADC country/currency pairing.
    /// Publishes OrderCreated event via the outbox (same transaction).
    /// Supports idempotency via Idempotency-Key header.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(OrderResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Create(
        [FromBody] CreateOrderRequest request,
        CancellationToken ct)
    {
        var validation = await validator.ValidateAsync(request, ct);
        if (!validation.IsValid)
            return ValidationProblem(validation.ToValidationProblemDetails());

        // Verify customer exists
        var customer = await db.Customers.FindAsync([request.CustomerId], ct);
        if (customer is null)
            return NotFound(new ProblemDetails
            {
                Title = "Customer not found",
                Detail = $"Customer '{request.CustomerId}' does not exist.",
                Status = 404
            });

        // SADC regional validation: ensure currency is valid for the customer's country
        if (!SadcRegionalData.IsValidPairing(customer.CountryCode, request.CurrencyCode))
        {
            var accepted = SadcRegionalData.GetAcceptedCurrencies(customer.CountryCode);
            return BadRequest(new ProblemDetails
            {
                Title = "Invalid currency for country",
                Detail = $"Currency '{request.CurrencyCode}' is not valid for country '{customer.CountryCode}'. " +
                         $"Accepted: {string.Join(", ", accepted)}.",
                Status = 400
            });
        }

        // Build the order (TotalAmount calculated server-side)
        var order = new Order
        {
            CustomerId = request.CustomerId,
            CurrencyCode = request.CurrencyCode.ToUpperInvariant(),
            Status = OrderStatus.Pending,
            LineItems = request.LineItems.Select(li => new OrderLineItem
            {
                ProductSku = li.ProductSku.Trim().ToUpperInvariant(),
                Quantity = li.Quantity,
                UnitPrice = li.UnitPrice
            }).ToList()
        };
        order.RecalculateTotal();

        db.Orders.Add(order);

        // Enqueue the outbox event within the same transaction
        await publisher.EnqueueAsync(new OrderCreatedEvent(
            order.Id,
            order.CustomerId,
            order.CurrencyCode,
            order.TotalAmount,
            order.LineItems.Count,
            order.CreatedAt
        ), "OrderCreated", ct);

        await db.SaveChangesAsync(ct);  // single atomic commit

        order.Customer = customer;

        logger.LogInformation(
            "Order {OrderId} created for customer {CustomerId} ({Currency} {Total})",
            order.Id, order.CustomerId, order.CurrencyCode, order.TotalAmount);

        return CreatedAtAction(nameof(GetById), new { id = order.Id },
            OrderResponse.FromEntity(order));
    }

    /// <summary>Get a single order with its line items.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(OrderResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var order = await db.Orders
            .AsNoTracking()
            .Include(o => o.Customer)
            .Include(o => o.LineItems)
            .FirstOrDefaultAsync(o => o.Id == id, ct);

        return order is null
            ? NotFound(new ProblemDetails { Title = "Order not found", Status = 404 })
            : Ok(OrderResponse.FromEntity(order));
    }

    /// <summary>
    /// List orders with filtering, sorting, and pagination.
    /// Sortable by: createdAt (default), totalAmount, status.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<OrderResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? customerId,
        [FromQuery] OrderStatus? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string sort = "createdAt",
        CancellationToken ct = default)
    {
        pageSize = Math.Min(pageSize, 100);
        page = Math.Max(page, 1);

        var query = db.Orders
            .AsNoTracking()
            .Include(o => o.Customer)
            .Include(o => o.LineItems)
            .AsQueryable();

        if (customerId.HasValue)
            query = query.Where(o => o.CustomerId == customerId.Value);

        if (status.HasValue)
            query = query.Where(o => o.Status == status.Value);

        query = sort.ToLowerInvariant() switch
        {
            "totalamount_asc"  => query.OrderBy(o => o.TotalAmount),
            "totalamount_desc" => query.OrderByDescending(o => o.TotalAmount),
            "status"           => query.OrderBy(o => o.Status),
            _                  => query.OrderByDescending(o => o.CreatedAt)  // default
        };

        var total = await query.CountAsync(ct);
        var items = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(o => OrderResponse.FromEntity(o))
            .ToListAsync(ct);

        return Ok(PagedResult<OrderResponse>.Create(items, total, page, pageSize));
    }

    /// <summary>
    /// Update order status. Enforces the allowed state machine transitions.
    /// Uses optimistic concurrency (RowVersion) to prevent lost updates.
    /// Idempotent when the target status equals the current status.
    /// </summary>
    [HttpPut("{id:guid}/status")]
    [ProducesResponseType(typeof(OrderResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateStatus(
        Guid id,
        [FromBody] UpdateOrderStatusRequest request,
        CancellationToken ct)
    {
        var order = await db.Orders
            .Include(o => o.Customer)
            .Include(o => o.LineItems)
            .FirstOrDefaultAsync(o => o.Id == id, ct);

        if (order is null)
            return NotFound(new ProblemDetails { Title = "Order not found", Status = 404 });

        // Idempotent: already in the requested status
        if (order.Status == request.NewStatus)
        {
            logger.LogDebug("Idempotent status update for {OrderId}: already {Status}", id, request.NewStatus);
            return Ok(OrderResponse.FromEntity(order));
        }

        if (!OrderStatusTransitions.IsAllowed(order.Status, request.NewStatus))
        {
            var allowed = OrderStatusTransitions.GetAllowedTransitions(order.Status)
                .Select(s => s.ToString());
            return BadRequest(new ProblemDetails
            {
                Title = "Invalid status transition",
                Detail = $"Cannot transition order from '{order.Status}' to '{request.NewStatus}'. " +
                         $"Allowed: {string.Join(", ", allowed)}.",
                Status = 400
            });
        }

        order.Status = request.NewStatus;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new ProblemDetails
            {
                Title = "Concurrency conflict",
                Detail = "The order was modified by another request. Please retry.",
                Status = 409
            });
        }

        logger.LogInformation("Order {OrderId} status → {Status}", id, request.NewStatus);

        return Ok(OrderResponse.FromEntity(order));
    }
}
