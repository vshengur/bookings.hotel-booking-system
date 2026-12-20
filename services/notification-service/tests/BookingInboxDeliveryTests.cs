#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using NUnit.Framework;

using NotificationService.Hubs;

namespace NotificationService.Tests;

[NonParallelizable]
public class BookingInboxDeliveryTests
{
    [Test]
    public async Task OnlyCommittedChangesSignalTheOwnerAndNoPayloadLeavesTheServer()
    {
        var connection = Environment.GetEnvironmentVariable("NOTIFICATION_TEST_POSTGRES");
        if (string.IsNullOrEmpty(connection)) Assert.Ignore("Requires an isolated PostgreSQL database.");
        if (new NpgsqlConnectionStringBuilder(connection).Database != "notification_test")
            Assert.Fail("Expected isolated notification_test database.");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        await using var db = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connection)
            { ApplicationName = "inbox-test-" + Guid.NewGuid() }.ConnectionString);
        await new BookingInbox(db).InitializeAsync(ct);

        var owner = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        var received = new ConcurrentQueue<Guid>();
        var notified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clients = new Mock<IHubClients>(MockBehavior.Strict);
        var proxy = new Mock<IClientProxy>(MockBehavior.Strict);
        proxy.Setup(p => p.SendCoreAsync("BookingInboxChanged", It.Is<object?[]>(a => a.Length == 0),
                It.IsAny<CancellationToken>()))
            .Callback(() => notified.TrySetResult()).Returns(Task.CompletedTask);
        clients.Setup(c => c.User(It.IsAny<string>())).Returns((string recipient) =>
        {
            received.Enqueue(Guid.Parse(recipient));
            return proxy.Object;
        });
        var hub = new Mock<IHubContext<BookingHub>>();
        hub.SetupGet(h => h.Clients).Returns(clients.Object);
        using var listener = new BookingInboxListener(db, hub.Object, NullLogger<BookingInboxListener>.Instance);
        await listener.StartAsync(ct);
        try
        {
            await using var writer = await db.OpenConnectionAsync(ct);
            await using var ready = new NpgsqlCommand("""
                SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE application_name = current_setting('application_name')
                    AND state = 'idle' AND query = 'LISTEN booking_inbox')
                """, writer);
            while (!Equals(await ready.ExecuteScalarAsync(ct), true)) await Task.Delay(20, ct);

            async Task InsertNotice(Guid recipient)
            {
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO booking_notifications (id,booking_id,guest_id,status,check_in,check_out,created_at)
                    VALUES (gen_random_uuid(),gen_random_uuid(),$1,'Expired',current_date,current_date+1,now())
                    """, writer);
                cmd.Parameters.AddWithValue(recipient);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await using (var rollback = await writer.BeginTransactionAsync(ct))
            {
                await InsertNotice(stranger);
                await rollback.RollbackAsync(ct);
            }
            await using (var commit = await writer.BeginTransactionAsync(ct))
            {
                await InsertNotice(owner);
                Assert.That(received, Is.Empty);
                await commit.CommitAsync(ct);
            }
            await notified.Task.WaitAsync(ct);
            Assert.That(received, Is.EqualTo(new[] { owner }));
            clients.Verify(c => c.User(owner.ToString()), Times.Once);
            clients.VerifyNoOtherCalls();
            var notice = await new BookingInbox(db).RecentAsync(owner, ct);
            Assert.That(notice[0].Status, Is.EqualTo("Expired"));
        }
        finally { await listener.StopAsync(CancellationToken.None); }
    }

    [TestCase(null)]
    [TestCase("invalid")]
    [TestCase("1")]
    public async Task MissingOrExpiredSessionCannotStayConnected(string? expires)
    {
        var connection = new Mock<HubCallerContext>();
        var claims = new ClaimsIdentity();
        if (expires != null) claims.AddClaim(new Claim("exp", expires));
        connection.SetupGet(x => x.User).Returns(new ClaimsPrincipal(claims));
        using var hub = new BookingHub { Context = connection.Object };
        await hub.OnConnectedAsync();
        connection.Verify(x => x.Abort(), Times.Once);
    }

    [Test]
    public async Task ConnectedSessionClosesWhenTokenExpires()
    {
        using var disconnected = new CancellationTokenSource();
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new Mock<HubCallerContext>();
        var expiry = DateTimeOffset.UtcNow.AddSeconds(2).ToUnixTimeSeconds();
        connection.SetupGet(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("exp", expiry.ToString()) }, "test")));
        connection.SetupGet(x => x.ConnectionAborted).Returns(disconnected.Token);
        connection.Setup(x => x.Abort()).Callback(() => aborted.TrySetResult());
        using var hub = new BookingHub { Context = connection.Object };
        await hub.OnConnectedAsync();
        Assert.That(aborted.Task.IsCompleted, Is.False);
        await aborted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        disconnected.Cancel();
        connection.Verify(x => x.Abort(), Times.Once);
    }
}
