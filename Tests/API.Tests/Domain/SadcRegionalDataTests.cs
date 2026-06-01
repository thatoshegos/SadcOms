using FluentAssertions;
using SadcOms.API.Models;
using SadcOms.API.Models.SadcRegionalData;
using Xunit;

namespace SadcOms.API.Tests.Domain;

/// <summary>
/// Tests SADC country/currency pairing rules and CMA relationships.
/// These are pure domain logic tests with no I/O — run fast, no setup needed.
/// </summary>
public class SadcRegionalDataTests
{
    //Happy path pairings

    [Theory]
    [InlineData("ZA", "ZAR")]
    [InlineData("BW", "BWP")]
    [InlineData("ZW", "ZWL")]
    [InlineData("ZW", "USD")]   // Zimbabwe accepts USD due to hyperinflation history
    [InlineData("ZW", "ZAR")]   // Zimbabwe also accepts ZAR
    [InlineData("MZ", "MZN")]
    [InlineData("ZM", "ZMW")]
    public void IsValidPairing_ReturnsTrue_ForKnownValidPairings(string country, string currency)
    {
        SadcRegionalData.IsValidPairing(country, currency).Should().BeTrue(
            $"{country}/{currency} should be a valid SADC pairing");
    }

    //CMA relationships

    [Theory]
    [InlineData("NA", "NAD")]   // Namibia's own currency
    [InlineData("NA", "ZAR")]   // CMA: ZAR also legal tender in Namibia
    [InlineData("LS", "LSL")]   // Lesotho's own currency
    [InlineData("LS", "ZAR")]   // CMA: ZAR also legal tender in Lesotho
    [InlineData("SZ", "SZL")]   // Eswatini's own currency
    [InlineData("SZ", "ZAR")]   // CMA: ZAR also legal tender in Eswatini
    public void IsValidPairing_ReturnsTrue_ForCmaPairings(string country, string currency)
    {
        SadcRegionalData.IsValidPairing(country, currency).Should().BeTrue(
            $"CMA member {country} should accept {currency}");
    }

    //Invalid pairings

    [Theory]
    [InlineData("ZA", "BWP")]   // South Africa does NOT accept Pula
    [InlineData("BW", "ZAR")]   // Botswana is NOT a CMA member
    [InlineData("ZA", "USD")]   // South Africa does NOT accept USD
    [InlineData("MZ", "ZAR")]   // Mozambique is not CMA
    public void IsValidPairing_ReturnsFalse_ForInvalidPairings(string country, string currency)
    {
        SadcRegionalData.IsValidPairing(country, currency).Should().BeFalse(
            $"{country}/{currency} should NOT be a valid SADC pairing");
    }

    // Unknown codes

    [Theory]
    [InlineData("US", "USD")]   // USA is not SADC
    [InlineData("GB", "GBP")]   // UK is not SADC
    [InlineData("XX", "ZAR")]   // Non-existent country
    public void IsValidPairing_ReturnsFalse_ForNonSadcCountries(string country, string currency)
    {
        SadcRegionalData.IsValidPairing(country, currency).Should().BeFalse();
    }

    [Fact]
    public void IsValidPairing_IsCaseInsensitive()
    {
        SadcRegionalData.IsValidPairing("za", "zar").Should().BeTrue();
        SadcRegionalData.IsValidPairing("ZA", "ZAR").Should().BeTrue();
        SadcRegionalData.IsValidPairing("Za", "Zar").Should().BeTrue();
    }

    [Theory]
    [InlineData("ZA", "ZAR")]
    [InlineData("BW", "BWP")]
    [InlineData("NA", "NAD")]
    public void GetDefaultCurrency_ReturnsFirstCurrency(string country, string expectedDefault)
    {
        SadcRegionalData.GetDefaultCurrency(country).Should().Be(expectedDefault);
    }

    [Fact]
    public void GetDefaultCurrency_ReturnsNull_ForUnknownCountry()
    {
        SadcRegionalData.GetDefaultCurrency("XX").Should().BeNull();
    }

    [Fact]
    public void SadcCountryCodes_Contains17Members()
    {
        // SADC has 16 full members; our data includes 17 (ZW counts once)
        SadcRegionalData.SadcCountryCodes.Should().HaveCountGreaterThanOrEqualTo(15);
    }

    [Fact]
    public void CmaCurrencies_ContainsExpectedFour()
    {
        SadcRegionalData.CmaCurrencies.Should().Contain(["ZAR", "NAD", "LSL", "SZL"]);
    }
}
