using FluentAssertions;
using SadcOms.API.Models.Entities;
using Xunit;

namespace SadcOms.API.Tests.Domain;

/// <summary>
/// Tests server-side TotalAmount calculation.
/// TotalAmount = Σ (Quantity × UnitPrice) for all line items.
/// Business rule: calculated server-side, never trusted from client.
/// </summary>
public class OrderTotalCalculationTests
{
    [Fact]
    public void RecalculateTotal_SingleLineItem_CorrectTotal()
    {
        var order = OrderWith(new OrderLineItem { Quantity = 3, UnitPrice = 50.00m });
        order.RecalculateTotal();
        order.TotalAmount.Should().Be(150.00m);
    }

    [Fact]
    public void RecalculateTotal_MultipleLineItems_SumsCorrectly()
    {
        var order = OrderWith(
            new OrderLineItem { Quantity = 2, UnitPrice = 100.00m },   // 200.00
            new OrderLineItem { Quantity = 5, UnitPrice = 19.99m },    //  99.95
            new OrderLineItem { Quantity = 1, UnitPrice = 0.50m }      //   0.50
        );
        order.RecalculateTotal();
        order.TotalAmount.Should().Be(300.45m);
    }

    [Fact]
    public void RecalculateTotal_ZeroUnitPrice_AllowedAndSumsCorrectly()
    {
        // Free items (e.g. promotional) are valid — UnitPrice >= 0
        var order = OrderWith(
            new OrderLineItem { Quantity = 1, UnitPrice = 0m },
            new OrderLineItem { Quantity = 2, UnitPrice = 25m }
        );
        order.RecalculateTotal();
        order.TotalAmount.Should().Be(50.00m);
    }

    [Fact]
    public void RecalculateTotal_EmptyLineItems_ProducesZero()
    {
        var order = new Order();
        order.RecalculateTotal();
        order.TotalAmount.Should().Be(0m);
    }

    [Fact]
    public void RecalculateTotal_IgnoresClientProvidedTotal()
    {
        // Even if the client-provided total is wrong, RecalculateTotal overwrites it
        var order = OrderWith(new OrderLineItem { Quantity = 1, UnitPrice = 10m });
        order.TotalAmount = 9999m;  // Client tried to tamper with the total
        order.RecalculateTotal();
        order.TotalAmount.Should().Be(10m, "server always recalculates, ignoring client value");
    }

    [Fact]
    public void RecalculateTotal_LargeQuantities_NoOverflow()
    {
        var order = OrderWith(
            new OrderLineItem { Quantity = 10_000, UnitPrice = 9999.9999m }
        );
        order.RecalculateTotal();
        order.TotalAmount.Should().Be(99_999_999m);
    }

    //Helpers

    private static Order OrderWith(params OrderLineItem[] items)
    {
        var order = new Order();
        foreach (var item in items)
        {
            item.OrderId = order.Id;
            order.LineItems.Add(item);
        }
        return order;
    }
}
