using System.Net.Mail;
using Grpc.Core;
using Grpc.Net.Client;
using Guest.V1;
using Microsoft.Extensions.DependencyInjection;

namespace Bookings.Guests;

public interface IGuestDirectory
{
    Task<string> LookupAsync(Guid owner, CancellationToken ct);
}

public static class GuestDirectoryRegistration
{
    public static void AddGuestDirectory(this IServiceCollection services, string? key)
    {
        if (key is null)
        {
            services.AddSingleton<IGuestDirectory>(new GuestDirectory(null, null));
            return;
        }
        if (key.Length < 32 || key.Any(c => c < '!' || c > '~'))
            throw new InvalidOperationException("Invalid guest lookup key.");
        services.AddSingleton(_ => GrpcChannel.ForAddress("http://guest-service:9090"));
        services.AddSingleton<IGuestDirectory>(sp => new GuestDirectory(
            new GuestService.GuestServiceClient(sp.GetRequiredService<GrpcChannel>()), key));
    }
}

// Never expose the real address to callers, payment providers or Mailpit.
internal sealed class GuestDirectory(GuestService.GuestServiceClient? client, string? key) : IGuestDirectory
{
    public async Task<string> LookupAsync(Guid owner, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (owner == Guid.Empty) return "missing";
        if (client == null) return "disabled";
        try
        {
            var response = await client.GetGuestEmailAsync(
                new GetGuestEmailRequest { GuestId = owner.ToString() },
                new Metadata { { "x-service-key", key! } }, DateTime.UtcNow.AddSeconds(2), ct);
            return MailAddress.TryCreate(response.Email, out var email) && email.Address == response.Email
                ? "found" : "invalid";
        }
        catch (RpcException ex) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException("Guest lookup cancelled.", ex, ct);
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
