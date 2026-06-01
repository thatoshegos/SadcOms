using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SadcOms.API.Data;
using SadcOms.API.Models;
using SadcOms.API.Models.Entities;

namespace SadcOms.API.Controllers;

[ApiController]
[Route("api/customers")]
[Produces("application/json")]
public class CustomersController(
    AppDbContext db,
    IValidator<CreateCustomerRequest> validator,
    ILogger<CustomersController> logger) : ControllerBase
{
    /// <summary>Create a new SADC customer.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(CustomerResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateCustomerRequest request,
        CancellationToken ct)
    {
        var validation = await validator.ValidateAsync(request, ct);
        if (!validation.IsValid)
            return ValidationProblem(validation.ToValidationProblemDetails());

        // Duplicate email check
        if (await db.Customers.AnyAsync(c => c.Email == request.Email, ct))
            return Conflict(new ProblemDetails
            {
                Title = "Email already exists",
                Detail = $"A customer with email '{request.Email}' already exists.",
                Status = 409
            });

        var customer = new Customer
        {
            Name = request.Name,
            Email = request.Email,
            CountryCode = request.CountryCode.ToUpperInvariant()
        };

        db.Customers.Add(customer);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Customer created {CustomerId} ({Email})", customer.Id, customer.Email);

        return CreatedAtAction(nameof(GetById), new { id = customer.Id },
            CustomerResponse.FromEntity(customer));
    }

    /// <summary>Get a customer by ID.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(CustomerResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var customer = await db.Customers.FindAsync([id], ct);
        return customer is null
            ? NotFound(new ProblemDetails { Title = "Customer not found", Status = 404 })
            : Ok(CustomerResponse.FromEntity(customer));
    }

    /// <summary>List customers with optional search and pagination.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<CustomerResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        pageSize = Math.Min(pageSize, 100);
        page = Math.Max(page, 1);

        var query = db.Customers.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(c =>
                c.Name.Contains(search) ||
                c.Email.Contains(search) ||
                c.CountryCode == search.ToUpperInvariant());

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(c => c.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => CustomerResponse.FromEntity(c))
            .ToListAsync(ct);

        return Ok(PagedResult<CustomerResponse>.Create(items, total, page, pageSize));
    }
}
