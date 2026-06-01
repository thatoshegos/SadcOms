using FluentValidation;
using SadcOms.API.Models;
using SadcOms.API.Models.SadcRegionalData;

namespace SadcOms.API.Validators;

public class CreateCustomerValidator : AbstractValidator<CreateCustomerRequest>
{
    public CreateCustomerValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required.")
            .MaximumLength(200);

        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress().WithMessage("A valid email address is required.")
            .MaximumLength(320);

        RuleFor(x => x.CountryCode)
            .NotEmpty()
            .Length(2).WithMessage("Country code must be ISO 3166-1 alpha-2 (2 characters).")
            .Must(code => SadcRegionalData.SadcCountryCodes.Contains(code))
            .WithMessage(x =>
                $"Country code '{x.CountryCode}' is not a recognized SADC member country. " +
                $"Valid codes: {string.Join(", ", SadcRegionalData.SadcCountryCodes.OrderBy(c => c))}.");
    }
}

public class CreateOrderValidator : AbstractValidator<CreateOrderRequest>
{
    public CreateOrderValidator()
    {
        RuleFor(x => x.CustomerId)
            .NotEmpty().WithMessage("CustomerId is required.");

        RuleFor(x => x.CurrencyCode)
            .NotEmpty()
            .Length(3).WithMessage("Currency code must be ISO 4217 (3 characters).")
            .Matches("^[A-Za-z]{3}$").WithMessage("Currency code must contain only letters.");

        RuleFor(x => x.LineItems)
            .NotEmpty().WithMessage("At least one line item is required.")
            .Must(items => items.Count <= 100).WithMessage("Maximum 100 line items per order.");

        RuleForEach(x => x.LineItems).SetValidator(new OrderLineItemValidator());
    }
}

public class OrderLineItemValidator : AbstractValidator<CreateOrderLineItemRequest>
{
    public OrderLineItemValidator()
    {
        RuleFor(x => x.ProductSku)
            .NotEmpty().WithMessage("ProductSku is required.")
            .MaximumLength(100);

        RuleFor(x => x.Quantity)
            .GreaterThan(0).WithMessage("Quantity must be greater than 0.");

        RuleFor(x => x.UnitPrice)
            .GreaterThanOrEqualTo(0).WithMessage("UnitPrice must be >= 0.");
    }
}
