namespace SadcOms.API.Models.Entities
{
    // Idempotency key storage
    public class IdempotencyRecord
    {
        public string Key { get; set; } = default!;
        public string Response { get; set; } = default!;
        public int StatusCode { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
