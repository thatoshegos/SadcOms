using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SadcOms.API.Data;
using SadcOms.API.Models;
using SadcOms.API.Services;
using SadcOms.API.Models.SadcRegionalData;

namespace SadcOms.API.Controllers;

[ApiController]
[Route("api/reports")]
[Produces("application/json")]
public class ReportsController(
    AppDbContext db,
    IFxProvider fx,
    ILogger<ReportsController> logger) : ControllerBase
{
    /// <summary>
    /// Returns all orders with their totals converted to ZAR.
    /// Uses mocked FX rates cached for 1 hour.
    /// Useful for consolidated reporting across SADC multi-currency orders.
    /// </summary>
    [HttpGet("orders/zar")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public async Task<IActionResult> OrdersInZar(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
    {
        pageSize = Math.Min(pageSize, 100);
        page = Math.Max(page, 1);

        var query = db.Orders.AsNoTracking().AsQueryable();

        if (fromDate.HasValue) query = query.Where(o => o.CreatedAt >= fromDate.Value);
        if (toDate.HasValue)   query = query.Where(o => o.CreatedAt <= toDate.Value);

        var total = await query.CountAsync(ct);
        var orders = await query
            .OrderByDescending(o => o.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        // Resolve unique currencies in batch to minimise cache look-ups
        var currencies = orders.Select(o => o.CurrencyCode).Distinct();
        var rates = new Dictionary<string, FxRate>();
        foreach (var currency in currencies)
            rates[currency] = await fx.GetFxRateAsync(currency, ct);

        var items = orders.Select(o =>
        {
            var rate = rates[o.CurrencyCode];
            var zarAmount = MockedFxProvider.ConvertToZar(o.TotalAmount, rate.Rate);
            return new OrderZarReportItem(
                o.Id, o.CurrencyCode, o.TotalAmount, zarAmount, rate.Rate, o.CreatedAt);
        }).ToList();

        var grandTotalZar = items.Sum(i => i.ZarAmount);

        logger.LogInformation("ZAR report generated: {Count} orders, total {GrandTotal} ZAR",
            items.Count, grandTotalZar);

        return Ok(new
        {
            Items = items,
            TotalCount = total,
            Page = page,
            PageSize = pageSize,
            TotalPages = (int)Math.Ceiling(total / (double)pageSize),
            GrandTotalZar = grandTotalZar,
            GeneratedAt = DateTime.UtcNow,
            Note = "FX rates are mocked and cached for 1 hour. CMA currencies (NAD, LSL, SZL) are 1:1 with ZAR."
        });
    }

    /// <summary>Get current FX rates for all SADC currencies relative to ZAR.</summary>
    [HttpGet("fx-rates")]
    [ProducesResponseType(typeof(IEnumerable<FxRate>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFxRates(CancellationToken ct)
    {
        var currencies = SadcRegionalData.CountryCurrencyMap.Values
            .SelectMany(c => c)
            .Distinct()
            .OrderBy(c => c);

        var rates = new List<FxRate>();
        foreach (var currency in currencies)
            rates.Add(await fx.GetFxRateAsync(currency, ct));

        return Ok(rates);
    }
}
