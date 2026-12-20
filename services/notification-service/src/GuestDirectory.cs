using System.Net.Mail;
using Grpc.Core;
using Guest.V1;

namespace NotificationService;

// Mailpit must never see the real address. Only persist the result of the lookup.
public sealed class GuestDirectory(GuestService.GuestServiceClient? client, string? key)
{
    public async Task<string> LookupAsync(Guid owner, CancellationToken ct)
    {
        if (client == null) return "disabled";
        try
        {
            var response = await client.GetGuestEmailAsync(
                new GetGuestEmailRequest { GuestId = owner.ToString() },
                new Metadata { { "x-service-key", key! } }, DateTime.UtcNow.AddSeconds(3), ct);
            return MailAddress.TryCreate(response.Email, out var email) && email.Address == response.Email
                ? "found" : "invalid";
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            // Profiles are optional for legacy bookings and guests with incomplete names.
            return "missing";
        }
        catch (RpcException) when (!ct.IsCancellationRequested)
        {
            return "unavailable";
        }
    }
}
