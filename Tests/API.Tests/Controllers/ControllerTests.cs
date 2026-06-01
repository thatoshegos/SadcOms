using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using SadcOms.API.Controllers;
using SadcOms.API.Data;
using SadcOms.API.Messaging;
using SadcOms.API.Models;
using SadcOms.API.Models.Entities;
using SadcOms.API.Validators;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SadcOms.API.Tests.Controllers;

/// <summary>
/// Controller tests using EF In-Memory provider.
/// These test the API layer (routing → controller → db) without HTTP overhead.
/// For full integration tests (HTTP, middleware, etc.) we would use
/// WebApplicationFactory with a real SQL Server instance.
/// </summary>
public class CustomersControllerTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly CustomersController _controller;

    public CustomersControllerTests()
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(opts);
        _controller = new CustomersController(
            _db,
            new CreateCustomerValidator(),
            NullLogger<CustomersController>.Instance);
    }

    [Fact]
    public async Task Create_ValidRequest_Returns201WithCustomer()
    {
        var req = new CreateCustomerRequest("Thabo Nkosi", "thabo@test.co.za", "ZA");

        var result = await _controller.Create(req, CancellationToken.None);

        var created = result.Should().BeOfType<CreatedAtActionResult>().Subject;
        var customer = created.Value.Should().BeOfType<CustomerResponse>().Subject;
        customer.Name.Should().Be("Thabo Nkosi");
        customer.CountryCode.Should().Be("ZA");
        customer.AcceptedCurrencies.Should().Contain("ZAR");
    }

    [Fact]
    public async Task Create_DuplicateEmail_Returns409()
    {
        var req = new CreateCustomerRequest("Thabo A", "dup@test.com", "ZA");
        await _controller.Create(req, CancellationToken.None);

        var req2 = new CreateCustomerRequest("Thabo B", "dup@test.com", "BW");
        var result = await _controller.Create(req2, CancellationToken.None);

        result.Should().BeOfType<ConflictObjectResult>();
    }

    [Fact]
    public async Task Create_InvalidCountryCode_Returns400()
    {
        var req = new CreateCustomerRequest("Alice", "alice@test.com", "US");  // not SADC
        var result = await _controller.Create(req, CancellationToken.None);
        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task GetById_ExistingCustomer_Returns200()
    {
        var req = new CreateCustomerRequest("Mpho", "mpho@test.co.za", "ZA");
        var createResult = (CreatedAtActionResult)await _controller.Create(req, CancellationToken.None);
        var customer = (CustomerResponse)createResult.Value!;

        var result = await _controller.GetById(customer.Id, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>()
            .Which.Value.Should().BeOfType<CustomerResponse>()
            .Which.Email.Should().Be("mpho@test.co.za");
    }

    [Fact]
    public async Task GetById_NotFound_Returns404()
    {
        var result = await _controller.GetById(Guid.NewGuid(), CancellationToken.None);
        result.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task List_WithSearch_FiltersCorrectly()
    {
        await _controller.Create(new CreateCustomerRequest("Thabo Nkosi", "t@za.com", "ZA"), CancellationToken.None);
        await _controller.Create(new CreateCustomerRequest("Kefilwe Molefe", "k@bw.com", "BW"), CancellationToken.None);

        var result = await _controller.List("Thabo", 1, 20, CancellationToken.None);

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        var paged = ok.Value.Should().BeOfType<PagedResult<CustomerResponse>>().Subject;
        paged.Items.Should().HaveCount(1);
        paged.Items[0].Name.Should().Be("Thabo Nkosi");
    }

    [Fact]
    public async Task List_PageSizeCappedAt100()
    {
        for (var i = 0; i < 5; i++)
            await _controller.Create(
                new CreateCustomerRequest($"Cust {i}", $"c{i}@test.com", "ZA"),
                CancellationToken.None);

        // Requesting 1000 rows should be silently capped at 100
        var result = await _controller.List(null, 1, 1000, CancellationToken.None);
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        var paged = ok.Value.Should().BeOfType<PagedResult<CustomerResponse>>().Subject;
        paged.PageSize.Should().Be(100);
    }

    public void Dispose() => _db.Dispose();
}

public class OrdersControllerTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly OrdersController _controller;
    private readonly Mock<IEventPublisher> _publisherMock;

    public OrdersControllerTests()
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(opts);
        _publisherMock = new Mock<IEventPublisher>();
        _publisherMock.Setup(p => p.EnqueueAsync(It.IsAny<object>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _controller = new OrdersController(
            _db,
            _publisherMock.Object,
            new CreateOrderValidator(),
            NullLogger<OrdersController>.Instance);
    }

    private async Task<Customer> SeedCustomerAsync(string countryCode = "ZA")
    {
        var c = new Customer
        {
            Name = "Test Customer",
            Email = $"test-{Guid.NewGuid()}@test.com",
            CountryCode = countryCode
        };
        _db.Customers.Add(c);
        await _db.SaveChangesAsync();
        return c;
    }

    [Fact]
    public async Task Create_ValidOrder_Returns201AndPublishesEvent()
    {
        var customer = await SeedCustomerAsync("ZA");
        var req = new CreateOrderRequest(customer.Id, "ZAR",
            [new CreateOrderLineItemRequest("SKU-001", 2, 50m)]);

        var result = await _controller.Create(req, CancellationToken.None);

        var created = result.Should().BeOfType<CreatedAtActionResult>().Subject;
        var order = created.Value.Should().BeOfType<OrderResponse>().Subject;
        order.Status.Should().Be(OrderStatus.Pending);
        order.TotalAmount.Should().Be(100m);  // 2 × 50

        // Verify the outbox event was enqueued
        _publisherMock.Verify(
            p => p.EnqueueAsync(It.IsAny<OrderCreatedEvent>(), "OrderCreated", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Create_InvalidCurrencyForCountry_Returns400()
    {
        var customer = await SeedCustomerAsync("ZA");  // ZA only accepts ZAR
        var req = new CreateOrderRequest(customer.Id, "BWP",  // BWP not valid for ZA
            [new CreateOrderLineItemRequest("SKU", 1, 10m)]);

        var result = await _controller.Create(req, CancellationToken.None);

        result.Should().BeOfType<BadRequestObjectResult>()
            .Which.Value.Should().BeOfType<ProblemDetails>()
            .Which.Title.Should().Contain("currency");
    }

    [Fact]
    public async Task Create_CmaMember_AcceptsZar()
    {
        var customer = await SeedCustomerAsync("NA");  // Namibia is CMA
        var req = new CreateOrderRequest(customer.Id, "ZAR",  // ZAR is valid for NA
            [new CreateOrderLineItemRequest("SKU", 1, 100m)]);

        var result = await _controller.Create(req, CancellationToken.None);
        result.Should().BeOfType<CreatedAtActionResult>();
    }

    [Fact]
    public async Task Create_TotalAmountIsCalculatedServerSide()
    {
        var customer = await SeedCustomerAsync("ZA");
        var req = new CreateOrderRequest(customer.Id, "ZAR", [
            new CreateOrderLineItemRequest("A", 3, 10m),   // 30
            new CreateOrderLineItemRequest("B", 2, 15.5m), // 31
        ]);

        var result = await _controller.Create(req, CancellationToken.None);
        var order = ((CreatedAtActionResult)result).Value as OrderResponse;

        order!.TotalAmount.Should().Be(61m, "TotalAmount = (3×10) + (2×15.5)");
    }

    [Fact]
    public async Task UpdateStatus_ValidTransition_ReturnsOk()
    {
        var customer = await SeedCustomerAsync();
        var createReq = new CreateOrderRequest(customer.Id, "ZAR",
            [new CreateOrderLineItemRequest("SKU", 1, 10m)]);
        var created = (CreatedAtActionResult)await _controller.Create(createReq, CancellationToken.None);
        var order = (OrderResponse)created.Value!;

        var result = await _controller.UpdateStatus(order.Id,
            new UpdateOrderStatusRequest(OrderStatus.Paid), CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>()
            .Which.Value.Should().BeOfType<OrderResponse>()
            .Which.Status.Should().Be(OrderStatus.Paid);
    }

    [Fact]
    public async Task UpdateStatus_InvalidTransition_Returns400()
    {
        var customer = await SeedCustomerAsync();
        var createReq = new CreateOrderRequest(customer.Id, "ZAR",
            [new CreateOrderLineItemRequest("SKU", 1, 10m)]);
        var created = (CreatedAtActionResult)await _controller.Create(createReq, CancellationToken.None);
        var order = (OrderResponse)created.Value!;

        // Pending → Fulfilled is not allowed (must go through Paid first)
        var result = await _controller.UpdateStatus(order.Id,
            new UpdateOrderStatusRequest(OrderStatus.Fulfilled), CancellationToken.None);

        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task UpdateStatus_SameStatus_IsIdempotent()
    {
        var customer = await SeedCustomerAsync();
        var createReq = new CreateOrderRequest(customer.Id, "ZAR",
            [new CreateOrderLineItemRequest("SKU", 1, 10m)]);
        var created = (CreatedAtActionResult)await _controller.Create(createReq, CancellationToken.None);
        var order = (OrderResponse)created.Value!;

        // Calling the same transition twice should return 200, not an error
        var first  = await _controller.UpdateStatus(order.Id,
            new UpdateOrderStatusRequest(OrderStatus.Pending), CancellationToken.None);
        var second = await _controller.UpdateStatus(order.Id,
            new UpdateOrderStatusRequest(OrderStatus.Pending), CancellationToken.None);

        first.Should().BeOfType<OkObjectResult>();
        second.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task GetById_NotFound_Returns404()
    {
        var result = await _controller.GetById(Guid.NewGuid(), CancellationToken.None);
        result.Should().BeOfType<NotFoundObjectResult>();
    }

    public void Dispose() => _db.Dispose();
}
