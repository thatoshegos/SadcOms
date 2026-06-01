using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;

namespace SadcOms.API;

public static class Extensions
{
    /// <summary>Converts FluentValidation results to ASP.NET Core ValidationProblemDetails.</summary>
    public static ValidationProblemDetails ToValidationProblemDetails(this ValidationResult result)
    {
        var details = new ValidationProblemDetails();
        foreach (var error in result.Errors)
        {
            if (!details.Errors.TryGetValue(error.PropertyName, out var existing))
                details.Errors[error.PropertyName] = [error.ErrorMessage];
            else
                details.Errors[error.PropertyName] = [.. existing, error.ErrorMessage];
        }
        return details;
    }
}
