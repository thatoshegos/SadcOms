using SadcOms.API.Models.Entities;
using SadcOms.API.Models.SadcRegionalData;
namespace SadcOms.API.Models;

//Customer DTOs

public record CreateCustomerRequest(
    string Name,
    string Email,
    string CountryCode
);

public record CustomerResponse(
    Guid Id,
    string Name,
    string Email,
    string CountryCode,
    string[] AcceptedCurrencies,
    DateTime CreatedAt
)
{
    public static CustomerResponse FromEntity(Customer c) => new(
        c.Id, c.Name, c.Email, c.CountryCode, SadcRegionalData.SadcRegionalData.GetAcceptedCurrencies(c.CountryCode),
        c.CreatedAt
    );
}

// Order DTOs

public record CreateOrderLineItemRequest(
    string ProductSku,
    int Quantity,
    decimal UnitPrice
);

public record CreateOrderRequest(
    Guid CustomerId,
    string CurrencyCode,
    List<CreateOrderLineItemRequest> LineItems
);

public record UpdateOrderStatusRequest(
    OrderStatus NewStatus
);

public record OrderLineItemResponse(
    Guid Id,
    string ProductSku,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal
)
{
    public static OrderLineItemResponse FromEntity(OrderLineItem li) => new(
        li.Id, li.ProductSku, li.Quantity, li.UnitPrice, li.Quantity * li.UnitPrice
    );
}

public record OrderResponse(
    Guid Id,
    Guid CustomerId,
    string CustomerName,
    OrderStatus Status,
    string StatusLabel,
    string CurrencyCode,
    decimal TotalAmount,
    DateTime CreatedAt,
    List<OrderLineItemResponse> LineItems,
    string[] AllowedTransitions
)
{
    public static OrderResponse FromEntity(Order o) => new(
        o.Id,
        o.CustomerId,
        o.Customer?.Name ?? string.Empty,
        o.Status,
        o.Status.ToString(),
        o.CurrencyCode,
        o.TotalAmount,
        o.CreatedAt,
        o.LineItems.Select(OrderLineItemResponse.FromEntity).ToList(),
        OrderStatusTransitions.GetAllowedTransitions(o.Status).Select(s => s.ToString()).ToArray()
    );
}

//Pagination

public record PagedResult<T>(
    List<T> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages
)
{
    public static PagedResult<T> Create(List<T> items, int totalCount, int page, int pageSize) =>
        new(items, totalCount, page, pageSize,
            (int)Math.Ceiling(totalCount / (double)pageSize));
}

// FX / Reporting

public record FxRate(string FromCurrency, string ToCurrency, decimal Rate, DateTime CachedAt);

public record OrderZarReportItem(
    Guid OrderId,
    string CurrencyCode,
    decimal OriginalAmount,
    decimal ZarAmount,
    decimal FxRate,
    DateTime OrderDate
);

//Events

public record OrderCreatedEvent(
    Guid OrderId,
    Guid CustomerId,
    string CurrencyCode,
    decimal TotalAmount,
    int LineItemCount,
    DateTime CreatedAt
);
