using Bookings.Common;
using Bookings.Common.Events;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PaymentService.Infrastructure.Persistence
{
    public class PaymentDbContext : DbContext
    {
        public PaymentDbContext(DbContextOptions<PaymentDbContext> opts) : base(opts) { }

        public DbSet<PaymentIntent> PaymentIntents => Set<PaymentIntent>();
        public DbSet<WebhookEvent> WebhookEvents => Set<WebhookEvent>();

        protected override void OnModelCreating(ModelBuilder mb)
        {
            base.OnModelCreating(mb);

            mb.Entity<WebhookEvent>(e =>
            {
                e.HasKey(x => x.EventId);
                e.Property(x => x.EventId).HasMaxLength(128);
                e.Property(x => x.Status).HasMaxLength(32);
            });

            mb.Entity<PaymentIntent>(e =>
            {
                e.HasIndex(p => p.BookingId).IsUnique();
                e.Property(p => p.Currency).HasMaxLength(3);
                e.Property(p => p.Status).HasMaxLength(32);
                e.Property(p => p.ProviderRef).HasMaxLength(256);
            });
        }

        public override async Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            var domainEvents = ChangeTracker
                .Entries<Entity>()
                .SelectMany(e => e.Entity.DomainEvents)
                .ToList();

            var result = await base.SaveChangesAsync(ct);

            if (domainEvents.Count != 0)
            {
                var dispatcher = this.GetService<IDomainEventDispatcher>();
                await dispatcher.DispatchAsync(domainEvents, ct);
            }

            ChangeTracker
                .Entries<Entity>()
                .ToList()
                .ForEach(e => e.Entity.ClearEvents());

            return result;
        }
    }

    public class WebhookEvent
    {
        public string EventId { get; set; } = string.Empty;
        public Guid MessageId { get; set; }
        public Guid BookingId { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime? PublishedAt { get; set; }
    }

    public class PaymentIntent
    {
        public Guid Id { get; set; }
        public Guid BookingId { get; set; }
        public long Amount { get; set; }
        public string Currency { get; set; } = "EUR";
        public string Status { get; set; } = "pending";
        public string? ProviderRef { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
