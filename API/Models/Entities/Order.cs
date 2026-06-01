namespace SadcOms.API.Models.Entities
{
    public class Order
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid CustomerId { get; set; }
        public Customer Customer { get; set; } = default!;
        public OrderStatus Status { get; set; } = OrderStatus.Pending;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CurrencyCode { get; set; } = default!;  // ISO 4217
        public decimal TotalAmount { get; set; }

        // Optimistic concurrency token
        [System.ComponentModel.DataAnnotations.Timestamp]
        public byte[]? RowVersion { get; set; }

        public ICollection<OrderLineItem> LineItems { get; set; } = new List<OrderLineItem>();

        public void RecalculateTotal()
        {
            TotalAmount = LineItems.Sum(li => li.Quantity * li.UnitPrice);
        }
    }

    public enum OrderStatus
    {
        Pending = 0,
        Paid = 1,
        Fulfilled = 2,
        Cancelled = 3
    }
}
