using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Infrastructure.Adapters;

public sealed class PropertyDirectory(HttpClient client)
{
    private sealed record Hotel(long Id);
    private sealed record Room(long Id, [property: JsonPropertyName("hotel_id")] long HotelId,
        [property: JsonPropertyName("room_number")] string Number);
    private sealed record Catalogue(Hotel[] Hotels, Room[] Rooms);

    // Room проверяет назначение по исходному токену при каждом чтении и каждой записи.
    public async Task<(int Status, Dictionary<long, string> Rooms)> ResolveAsync(
        long hotelId, string bearer, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/rooms/catalogue");
            request.Headers.TryAddWithoutValidation("Authorization", bearer);
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return (403, []);
            if (response.StatusCode != HttpStatusCode.OK) return (503, []);
            var data = await response.Content.ReadFromJsonAsync<Catalogue>(cancellationToken: ct);
            if (data?.Hotels == null || data.Rooms == null) return (503, []);
            if (!data.Hotels.Any(h => h.Id == hotelId)) return (404, []);
            return (200, data.Rooms.Where(r => r.HotelId == hotelId).ToDictionary(r => r.Id, r => r.Number));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return (503, []);
        }
    }
}
