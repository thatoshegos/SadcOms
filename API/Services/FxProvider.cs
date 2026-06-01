using Microsoft.Extensions.Caching.Memory;
using SadcOms.API.Models;

namespace SadcOms.API.Services;

public interface IFxProvider
{
    Task<decimal> GetRateToZarAsync(string fromCurrency, CancellationToken ct = default);
    Task<FxRate> GetFxRateAsync(string fromCurrency, CancellationToken ct = default);
}

/// <summary>
/// Mocked FX provider with representative SADC rates as of Q1 2024.
/// Rates are cached for 1 hour (configurable). CMA currencies are 1:1 with ZAR.
/// Rounding: 4 decimal places internally, 2 for reporting display.
/// </summary>
public sealed class MockedFxProvider(
    IMemoryCache cache,
    ILogger<MockedFxProvider> logger) : IFxProvider
{
    // Rates to ZAR — approximate Q1 2024 rates for demonstration.
    // CMA currencies (NAD, LSL, SZL) are pegged 1:1 to ZAR.
    private static readonly Dictionary<string, decimal> _ratestoZar = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ZAR"] = 1.0000m,
        ["NAD"] = 1.0000m,   // CMA peg
        ["LSL"] = 1.0000m,   // CMA peg
        ["SZL"] = 1.0000m,   // CMA peg
        ["BWP"] = 1.3800m,   // 1 BWP ≈ 1.38 ZAR
        ["ZWL"] = 0.0038m,   // 1 ZWL ≈ 0.0038 ZAR (indicative)
        ["USD"] = 18.6000m,  // 1 USD ≈ 18.60 ZAR
        ["MZN"] = 0.2900m,   // 1 MZN ≈ 0.29 ZAR
        ["ZMW"] = 0.7200m,   // 1 ZMW ≈ 0.72 ZAR
        ["MWK"] = 0.0105m,
        ["TZS"] = 0.0072m,
        ["MGA"] = 0.0041m,
        ["AOA"] = 0.0224m,
        ["CDF"] = 0.0065m,
        ["BIF"] = 0.0065m,
        ["KMF"] = 0.0404m,
        ["SCR"] = 1.3500m,
        ["MUR"] = 0.4100m,
    };

    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);

    public async Task<decimal> GetRateToZarAsync(string fromCurrency, CancellationToken ct = default)
    {
        var rate = await GetFxRateAsync(fromCurrency, ct);
        return rate.Rate;
    }

    public Task<FxRate> GetFxRateAsync(string fromCurrency, CancellationToken ct = default)
    {
        var cacheKey = $"fx:{fromCurrency.ToUpperInvariant()}:ZAR";

        var result = cache.GetOrCreate(cacheKey, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheDuration;

            if (!_ratestoZar.TryGetValue(fromCurrency, out var rate))
            {
                logger.LogWarning("No FX rate found for {Currency}, defaulting to 1.0", fromCurrency);
                rate = 1.0m;
            }

            // In production: add slight randomisation to simulate live feed,
            // or call an actual FX API (e.g. ExchangeRate-API, Open Exchange Rates).
            logger.LogDebug("FX rate {From}→ZAR = {Rate} (cached for {Duration})",
                fromCurrency, rate, CacheDuration);

            return new FxRate(fromCurrency.ToUpperInvariant(), "ZAR", rate, DateTime.UtcNow);
        });

        return Task.FromResult(result!);
    }

    /// <summary>
    /// Converts an amount to ZAR, rounded to 2 decimal places for reporting.
    /// Uses ROUND_HALF_UP (MidpointRounding.AwayFromZero) per common financial convention.
    /// </summary>
    public static decimal ConvertToZar(decimal amount, decimal rate) =>
        Math.Round(amount * rate, 2, MidpointRounding.AwayFromZero);
}
