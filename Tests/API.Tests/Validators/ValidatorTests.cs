using FluentAssertions;
using FluentValidation.TestHelper;
using SadcOms.API.Models;
using SadcOms.API.Validators;
using Xunit;

namespace SadcOms.API.Tests.Validators;

public class CreateCustomerValidatorTests
{
    private readonly CreateCustomerValidator _validator = new();

    [Fact]
    public void Valid_Request_PassesValidation()
    {
        var req = new CreateCustomerRequest("Thabo Nkosi", "thabo@example.co.za", "ZA");
        var result = _validator.TestValidate(req);
        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Empty_Name_FailsValidation(string? name)
    {
        var req = new CreateCustomerRequest(name!, "email@test.com", "ZA");
        var result = _validator.TestValidate(req);
        result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("@nodomain")]
    [InlineData("")]
    public void Invalid_Email_FailsValidation(string email)
    {
        var req = new CreateCustomerRequest("Name", email, "ZA");
        var result = _validator.TestValidate(req);
        result.ShouldHaveValidationErrorFor(x => x.Email);
    }

    [Theory]
    [InlineData("US")]   // valid ISO code but not SADC
    [InlineData("ZZZ")] // too long
    [InlineData("Z")]   // too short
    [InlineData("")]
    public void NonSadc_Or_Invalid_CountryCode_FailsValidation(string countryCode)
    {
        var req = new CreateCustomerRequest("Name", "e@test.com", countryCode);
        var result = _validator.TestValidate(req);
        result.ShouldHaveValidationErrorFor(x => x.CountryCode);
    }

    [Theory]
    [InlineData("ZA")]
    [InlineData("BW")]
    [InlineData("NA")]
    [InlineData("LS")]
    [InlineData("SZ")]
    [InlineData("ZW")]
    public void Valid_Sadc_CountryCodes_PassValidation(string code)
    {
        var req = new CreateCustomerRequest("Name", "e@test.com", code);
        var result = _validator.TestValidate(req);
        result.ShouldNotHaveValidationErrorFor(x => x.CountryCode);
    }
}

public class CreateOrderValidatorTests
{
    private readonly CreateOrderValidator _validator = new();

    [Fact]
    public void Valid_Order_PassesValidation()
    {
        var req = new CreateOrderRequest(
            Guid.NewGuid(), "ZAR",
            [new CreateOrderLineItemRequest("SKU-001", 2, 99.99m)]
        );
        var result = _validator.TestValidate(req);
        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Empty_LineItems_FailsValidation()
    {
        var req = new CreateOrderRequest(Guid.NewGuid(), "ZAR", []);
        var result = _validator.TestValidate(req);
        result.ShouldHaveValidationErrorFor(x => x.LineItems);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Zero_Or_Negative_Quantity_FailsValidation(int qty)
    {
        var req = new CreateOrderRequest(
            Guid.NewGuid(), "ZAR",
            [new CreateOrderLineItemRequest("SKU-001", qty, 10m)]
        );
        var result = _validator.TestValidate(req);
        result.ShouldHaveValidationErrorFor("LineItems[0].Quantity");
    }

    [Fact]
    public void Negative_UnitPrice_FailsValidation()
    {
        var req = new CreateOrderRequest(
            Guid.NewGuid(), "ZAR",
            [new CreateOrderLineItemRequest("SKU-001", 1, -1m)]
        );
        var result = _validator.TestValidate(req);
        result.ShouldHaveValidationErrorFor("LineItems[0].UnitPrice");
    }

    [Fact]
    public void Zero_UnitPrice_PassesValidation()
    {
        // Free items are allowed
        var req = new CreateOrderRequest(
            Guid.NewGuid(), "ZAR",
            [new CreateOrderLineItemRequest("PROMO-001", 1, 0m)]
        );
        var result = _validator.TestValidate(req);
        result.ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("ZA")]   // too short — must be 3 chars
    [InlineData("ZARR")] // too long
    [InlineData("123")]  // numeric
    public void Invalid_CurrencyCode_FailsValidation(string currency)
    {
        var req = new CreateOrderRequest(Guid.NewGuid(), currency,
            [new CreateOrderLineItemRequest("SKU", 1, 10m)]);
        var result = _validator.TestValidate(req);
        result.ShouldHaveValidationErrorFor(x => x.CurrencyCode);
    }
}
