using System.Security.Claims;
using Bookings.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NotificationService.Controllers;
using Npgsql;
using NUnit.Framework;

namespace NotificationService.Tests;

[NonParallelizable]
public sealed class NotificationTests
{
    private static NpgsqlDataSource TestDb()
    {
        var config = Environment.GetEnvironmentVariable("NOTIFICATION_TEST_POSTGRES");
        if (string.IsNullOrEmpty(config)) Assert.Ignore("Use deploy/scripts/test-bookings.ps1");
        if (new NpgsqlConnectionStringBuilder(config).Database != "notification_test") Assert.Fail("Wrong database");
        return NpgsqlDataSource.Create(config);
    }

    private static BookingStatusChangedV1 Event(string status) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        status, new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 3), DateTime.UtcNow);

    [TestCase("Expired")]
    [TestCase("Failed")]
    [TestCase("Confirmed")]
    [TestCase("Cancelled")]
    public async Task ReplaySchedulesOnlyOneTestEmail(string status)
    {
        await using var db = TestDb();
        var inbox = new BookingInbox(db);
        await inbox.InitializeAsync(default);
        var e = Event(status);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => inbox.RecordAsync(e, default)));
        await inbox.RecordAsync(e with { EventId = Guid.NewGuid() }, default);
        var notice = (await inbox.RecentAsync(e.GuestId, default)).Single();
        Assert.That(notice.Id, Is.EqualTo(e.EventId));
        Assert.That(notice.CheckIn, Is.EqualTo(e.CheckIn));
        await using var jobs = db.CreateCommand("SELECT count(*) FROM email_outbox WHERE notice_id=$1");
        jobs.Parameters.AddWithValue(e.EventId);
        Assert.That(await jobs.ExecuteScalarAsync(), Is.EqualTo(1));
        using var email = BookingEmail.Render(notice.Id, e.GuestId, e.BookingId, status, notice.CheckIn, notice.CheckOut);
        Assert.That(email.To.Single().Host, Is.EqualTo("guest.test"));
        Assert.That(email.Body, Does.Contain(e.BookingId.ToString()));
    }

    [TestCase("Created", "Booking created")]
    [TestCase("Reserved", "Payment received")]
    public async Task IntermediateMessagesAreEmailOnly(string status, string expected)
    {
        await using var db = TestDb();
        var inbox = new BookingInbox(db);
        await inbox.InitializeAsync(default);
        var e = Event(status);
        await inbox.RecordAsync(e, default);
        await inbox.RecordAsync(e, default);
        Assert.That(await inbox.RecentAsync(e.GuestId, default), Is.Empty);
        Assert.That(await inbox.MarkReadAsync(e.GuestId, e.EventId, default), Is.False);
        await using var jobs = db.CreateCommand("SELECT count(*) FROM email_outbox WHERE notice_id=$1");
        jobs.Parameters.AddWithValue(e.EventId);
        Assert.That(await jobs.ExecuteScalarAsync(), Is.EqualTo(1));
        using var email = BookingEmail.Render(e.EventId, e.GuestId, e.BookingId, status, e.CheckIn, e.CheckOut);
        Assert.That(email.Subject, Is.EqualTo(expected));
    }

    [TestCase("Confirmed", "A<&01", "A&lt;&amp;01")]
    [TestCase("Confirmed", null, null)]
    [TestCase("Cancelled", "A<&01", null)]
    public async Task PmsNumberIsPrivateToTheFirstConfirmationEmail(string status, string? number, string? encoded)
    {
        await using var db = TestDb();
        var inbox = new BookingInbox(db);
        await inbox.InitializeAsync(default);
        var e = Event(status) with { PmsNumber = number };
        await inbox.RecordAsync(e, default);
        await inbox.RecordAsync(e with { EventId = Guid.NewGuid(), PmsNumber = "unexpected" }, default);
        await using var lookup = db.CreateCommand("SELECT pms_number FROM booking_notifications WHERE id=$1");
        lookup.Parameters.AddWithValue(e.EventId);
        var saved = await lookup.ExecuteScalarAsync() as string;
        Assert.That(saved, Is.EqualTo(status == "Confirmed" ? number : null));
        using var email = BookingEmail.Render(e.EventId, e.GuestId, e.BookingId, e.Status, e.CheckIn, e.CheckOut, saved);
        if (encoded != null) Assert.That(email.Body, Does.Contain("Confirmation number: " + encoded));
        else Assert.That(email.Body, Does.Not.Contain("Confirmation number:"));
    }

    [Test]
    public async Task OnlyOwnerMayReadOrOptOut()
    {
        await using var db = TestDb();
        var inbox = new BookingInbox(db);
        await inbox.InitializeAsync(default);
        var e = Event("Confirmed");
        var api = new BookingNotificationsController(inbox);
        var context = new DefaultHttpContext();
        api.ControllerContext.HttpContext = context;
        Assert.That(await api.Recent(default), Is.TypeOf<UnauthorizedResult>());
        Assert.That(await api.UpdatePreferences(new(false), default), Is.TypeOf<UnauthorizedResult>());
        context.User = Principal(e.GuestId);
        Assert.That(await api.UpdatePreferences(new(false), default), Is.TypeOf<NoContentResult>());
        await inbox.RecordAsync(e, default);
        await using var jobs = db.CreateCommand("SELECT count(*) FROM email_outbox WHERE notice_id=$1");
        jobs.Parameters.AddWithValue(e.EventId);
        Assert.That(await jobs.ExecuteScalarAsync(), Is.Zero);
        context.User = Principal(Guid.NewGuid());
        Assert.That(((OkObjectResult)await api.GetPreferences(default)).Value,
            Is.EqualTo(new BookingNotificationsController.Preferences(true)));
        Assert.That(((OkObjectResult)await api.Recent(default)).Value, Is.Empty);
        Assert.That(await api.MarkRead(e.EventId, default), Is.TypeOf<NotFoundResult>());
        Assert.That((await inbox.RecentAsync(e.GuestId, default)).Single().ReadAt, Is.Null);
        context.User = Principal(e.GuestId);
        Assert.That(await api.MarkRead(e.EventId, default), Is.TypeOf<NoContentResult>());
        var seen = (await inbox.RecentAsync(e.GuestId, default)).Single().ReadAt;
        Assert.That(seen, Is.Not.Null);
        Assert.That(await api.MarkRead(e.EventId, default), Is.TypeOf<NoContentResult>());
        Assert.That((await inbox.RecentAsync(e.GuestId, default)).Single().ReadAt, Is.EqualTo(seen));
    }

    private static ClaimsPrincipal Principal(Guid owner) => new(new ClaimsIdentity(new[] {
        new Claim(ClaimTypes.NameIdentifier, owner.ToString()), new Claim(ClaimTypes.Role, "admin")
    }, "test"));
}
