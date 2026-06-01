using SadcOms.API.Models.Entities;

namespace SadcOms.API.Models.SadcRegionalData
{
    /// <summary>
    /// Defines which order status transitions are legally permissible.
    /// FSM: Pending → Paid → Fulfilled | Pending/Paid → Cancelled
    /// </summary>
    public static class OrderStatusTransitions
    {
        private static readonly Dictionary<OrderStatus, HashSet<OrderStatus>> _allowed = new()
        {
            [OrderStatus.Pending] = [OrderStatus.Paid, OrderStatus.Cancelled],
            [OrderStatus.Paid] = [OrderStatus.Fulfilled, OrderStatus.Cancelled],
            [OrderStatus.Fulfilled] = [],   // terminal state
            [OrderStatus.Cancelled] = [],   // terminal state
        };

        public static bool IsAllowed(OrderStatus from, OrderStatus to) =>
            _allowed.TryGetValue(from, out var targets) && targets.Contains(to);

        public static IEnumerable<OrderStatus> GetAllowedTransitions(OrderStatus from) =>
            _allowed.TryGetValue(from, out var targets) ? targets : Enumerable.Empty<OrderStatus>();
    }
}
