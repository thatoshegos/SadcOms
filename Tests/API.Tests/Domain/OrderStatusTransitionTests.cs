using FluentAssertions;
using SadcOms.API.Models.SadcRegionalData;
using SadcOms.API.Models.Entities;
using Xunit;

namespace SadcOms.API.Tests.Domain;

/// <summary>
/// Tests the order lifecycle state machine.
/// FSM: Pending → Paid → Fulfilled (terminal)
///                     → Cancelled (terminal from Pending or Paid)
/// </summary>
public class OrderStatusTransitionTests
{
    //Allowed transitions

    [Theory]
    [InlineData(OrderStatus.Pending, OrderStatus.Paid)]
    [InlineData(OrderStatus.Pending, OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Paid,    OrderStatus.Fulfilled)]
    [InlineData(OrderStatus.Paid,    OrderStatus.Cancelled)]
    public void IsAllowed_ReturnsTrue_ForValidTransitions(OrderStatus from, OrderStatus to)
    {
        OrderStatusTransitions.IsAllowed(from, to).Should().BeTrue(
            $"{from} → {to} should be a valid transition");
    }

    //Disallowed transitions

    [Theory]
    [InlineData(OrderStatus.Pending,   OrderStatus.Fulfilled)]  // must go through Paid first
    [InlineData(OrderStatus.Fulfilled, OrderStatus.Paid)]       // terminal: no way back
    [InlineData(OrderStatus.Fulfilled, OrderStatus.Pending)]
    [InlineData(OrderStatus.Fulfilled, OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Cancelled, OrderStatus.Pending)]    // terminal: no resurrection
    [InlineData(OrderStatus.Cancelled, OrderStatus.Paid)]
    [InlineData(OrderStatus.Cancelled, OrderStatus.Fulfilled)]
    [InlineData(OrderStatus.Paid,      OrderStatus.Pending)]    // no backwards movement
    public void IsAllowed_ReturnsFalse_ForInvalidTransitions(OrderStatus from, OrderStatus to)
    {
        OrderStatusTransitions.IsAllowed(from, to).Should().BeFalse(
            $"{from} → {to} should NOT be allowed");
    }

    [Fact]
    public void Fulfilled_HasNoAllowedTransitions()
    {
        OrderStatusTransitions.GetAllowedTransitions(OrderStatus.Fulfilled)
            .Should().BeEmpty("Fulfilled is a terminal state");
    }

    [Fact]
    public void Cancelled_HasNoAllowedTransitions()
    {
        OrderStatusTransitions.GetAllowedTransitions(OrderStatus.Cancelled)
            .Should().BeEmpty("Cancelled is a terminal state");
    }

    [Fact]
    public void Pending_AllowsTwoPaths()
    {
        OrderStatusTransitions.GetAllowedTransitions(OrderStatus.Pending)
            .Should().BeEquivalentTo([OrderStatus.Paid, OrderStatus.Cancelled]);
    }

    [Fact]
    public void Paid_AllowsTwoPaths()
    {
        OrderStatusTransitions.GetAllowedTransitions(OrderStatus.Paid)
            .Should().BeEquivalentTo([OrderStatus.Fulfilled, OrderStatus.Cancelled]);
    }
}
