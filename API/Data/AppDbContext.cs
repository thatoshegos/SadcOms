using Microsoft.EntityFrameworkCore;
using SadcOms.API.Models.Entities;

namespace SadcOms.API.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLineItem> OrderLineItems => Set<OrderLineItem>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        // ── Customer ──────────────────────────────────────────────────────
        mb.Entity<Customer>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.Property(x => x.CountryCode).HasMaxLength(2).IsRequired();
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.CountryCode);
        });

        // ── Order ─────────────────────────────────────────────────────────
        mb.Entity<Order>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
            e.Property(x => x.TotalAmount).HasPrecision(18, 4);
            // Optimistic concurrency via RowVersion
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasOne(x => x.Customer)
             .WithMany(c => c.Orders)
             .HasForeignKey(x => x.CustomerId)
             .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.CustomerId);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.CreatedAt);
        });

        // ── OrderLineItem ─────────────────────────────────────────────────
        mb.Entity<OrderLineItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.ProductSku).HasMaxLength(100).IsRequired();
            e.Property(x => x.UnitPrice).HasPrecision(18, 4);
            e.HasOne(x => x.Order)
             .WithMany(o => o.LineItems)
             .HasForeignKey(x => x.OrderId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        // ── OutboxMessage ─────────────────────────────────────────────────
        mb.Entity<OutboxMessage>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.EventType).HasMaxLength(200).IsRequired();
            e.Property(x => x.Payload).IsRequired();
            e.HasIndex(x => x.ProcessedAt);  // unprocessed messages query
            e.HasIndex(x => x.CreatedAt);
        });

        // ── IdempotencyRecord ─────────────────────────────────────────────
        mb.Entity<IdempotencyRecord>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(128);
            e.Property(x => x.Response).IsRequired();
            e.HasIndex(x => x.CreatedAt);   // for cleanup
        });
    }

    /// <summary>Seeds reference/demo data. Called by migration or startup.</summary>
    public async Task SeedAsync()
    {
        if (await Customers.AnyAsync()) return;

        var customers = new[]
        {
            new Customer { Id = Guid.Parse("11111111-0000-0000-0000-000000000001"), Name = "Thabo Nkosi",    Email = "thabo@example.co.za", CountryCode = "ZA" },
            new Customer { Id = Guid.Parse("11111111-0000-0000-0000-000000000002"), Name = "Mpho Sithole",   Email = "mpho@example.co.za",  CountryCode = "ZA" },
            new Customer { Id = Guid.Parse("11111111-0000-0000-0000-000000000003"), Name = "Kefilwe Molefe", Email = "kefilwe@example.co.bw",CountryCode = "BW" },
            new Customer { Id = Guid.Parse("11111111-0000-0000-0000-000000000004"), Name = "Tendai Moyo",    Email = "tendai@example.co.zw", CountryCode = "ZW" },
            new Customer { Id = Guid.Parse("11111111-0000-0000-0000-000000000005"), Name = "Naledi Dlamini", Email = "naledi@example.co.sz", CountryCode = "SZ" },
        };

        Customers.AddRange(customers);
        await SaveChangesAsync();
    }
}
