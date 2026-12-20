using MassTransit;
using Microsoft.EntityFrameworkCore;
using PaymentService.Application.Messages;
using PaymentService.Infrastructure.Persistence;

namespace PaymentService.API.Services;

// At-least-once delivery: MessageId remains stable across retries and process restarts.
public sealed class WebhookOutboxWorker(IServiceScopeFactory scopes, ILogger<WebhookOutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
                var publisher = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();
                var pending = await db.WebhookEvents.Where(x => x.PublishedAt == null)
                    .OrderBy(x => x.CreatedAt).Take(50).ToListAsync(stoppingToken);
                foreach (var item in pending)
                {
                    await publisher.Publish(new PaymentStatusChanged(item.BookingId, item.Status),
                        ctx => ctx.MessageId = item.MessageId, stoppingToken);
                    item.PublishedAt = DateTime.UtcNow;
                    await db.SaveChangesAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Webhook outbox delivery failed; will retry"); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}
