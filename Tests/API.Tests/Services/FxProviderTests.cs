using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using SadcOms.API.Services;
using Xunit;

namespace SadcOms.API.Tests.Services;

public class FxProviderTests
{
    private static MockedFxProvider CreateProvider() =>
        new(new MemoryCache(new MemoryCacheOptions()), NullLogger<MockedFxProvider>.Instance);

    //CMA currencies are exactly 1:1

    [Theory]
    [InlineData("ZAR")]
    [InlineData("NAD")]
    [InlineData("LSL")]
    [InlineData("SZL")]
    public async Task CmaCurrencies_HaveOneToOneRateWithZar(string currency)
    {
        var provider = CreateProvider();
        var rate = await provider.GetRateToZarAsync(currency);
        rate.Should().Be(1.0000m, $"{currency} is pegged 1:1 to ZAR (CMA)");
    }

    [Fact]
    public async Task Zar_ToZar_ReturnsOne()
    {
        var provider = CreateProvider();
        var rate = await provider.GetRateToZarAsync("ZAR");
        rate.Should().Be(1.0m);
    }

    [Fact]
    public async Task Bwp_HasPositiveRate()
    {
        var provider = CreateProvider();
        var rate = await provider.GetRateToZarAsync("BWP");
        rate.Should().BeGreaterThan(0, "BWP should have a positive ZAR exchange rate");
    }

    [Fact]
    public async Task FxRate_IsCached_SecondCallReturnsSameValue()
    {
        var provider = CreateProvider();
        var first  = await provider.GetFxRateAsync("BWP");
        var second = await provider.GetFxRateAsync("BWP");
        second.Rate.Should().Be(first.Rate, "result should come from cache");
        second.CachedAt.Should().Be(first.CachedAt, "same cache entry, same timestamp");
    }

    //Rounding: ROUND_HALF_UP to 2 decimal places

    [Theory]
    [InlineData(100.000, 1.0,    100.00)]
    [InlineData(100.000, 18.60, 1860.00)]
    [InlineData(1.000,   18.60,   18.60)]
    [InlineData(0.001,   18.60,    0.02)] // rounds 0.0186 up to 0.02
    [InlineData(10.555,  1.0,      10.56)] // midpoint rounds away from zero
    public void ConvertToZar_RoundsCorrectly(decimal amount, decimal rate, decimal expected)
    {
        MockedFxProvider.ConvertToZar(amount, rate).Should().Be(expected);
    }

    [Fact]
    public async Task UnknownCurrency_DefaultsToRateOne_WithoutThrowing()
    {
        var provider = CreateProvider();
        // Should not throw; should default gracefully
        var rate = await provider.GetRateToZarAsync("XYZ");
        rate.Should().Be(1.0m, "unknown currency falls back to 1:1 rather than throwing");
    }
}
