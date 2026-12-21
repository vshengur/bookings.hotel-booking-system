using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.Exceptions;
using BookingService.Application.Commands;
using MediatR;
using Microsoft.Extensions.Configuration;

namespace BookingService.Infrastructure.Adapters;

public sealed class BookingRateBehavior(IHttpClientFactory clients, IConfiguration config)
    : IPipelineBehavior<CreateBookingCommand, Unit>
{
    private record Quote(long RoomId, decimal[] NightlyAmounts, decimal TotalPrice, string Currency);
    private record Room([property: JsonPropertyName("accommodation_type")] string AccommodationType);

    public async Task<Unit> Handle(CreateBookingCommand request, RequestHandlerDelegate<Unit> next, CancellationToken ct)
    {
        using var http = clients.CreateClient();
        var pricing = config["PricingService:Url"] ?? "http://pricing-service:5003";
        var rooms = config["RoomService:Url"] ?? "http://room-service:8083";
        foreach (var item in request.Items)
        {
            using var response = await http.PostAsJsonAsync($"{pricing}/api/pricing/calculate",
                new { item.RoomId, request.CheckIn, request.CheckOut }, ct);
            Quote? quote;
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                if (!config.GetValue<bool>("PricingService:AllowTestRates"))
                    throw new BusinessRuleException("Room rate unavailable.");
                var room = await http.GetFromJsonAsync<Room>($"{rooms}/api/rooms/{item.RoomId}", ct);
                var amount = room?.AccommodationType switch
                {
                    "villa" => 350m,
                    "entire_accommodation" => 200m,
                    "room" => 100m,
                    _ => throw new BusinessRuleException("Unknown accommodation type")
                };
                quote = new Quote(item.RoomId, Enumerable.Repeat(amount, item.Nights).ToArray(), amount * item.Nights, "EUR");
            }
            else
            {
                response.EnsureSuccessStatusCode();
                quote = await response.Content.ReadFromJsonAsync<Quote>(ct);
            }

            // Older clients can only accept a uniform rate. A matching average is insufficient.
            if (quote?.NightlyAmounts is not { Length: > 0 } amounts || quote.RoomId != item.RoomId ||
                amounts.Length != item.Nights || amounts.Sum() != quote.TotalPrice ||
                quote.Currency != item.PricePerNight.Currency || amounts[0] != item.PricePerNight.Amount ||
                (item.NightlyAmounts == null ? amounts.Any(a => a != amounts[0]) : !amounts.SequenceEqual(item.NightlyAmounts)))
                throw new BusinessRuleException("Room rate unavailable or changed. Refresh the booking.");
        }
        return await next(ct);
    }
}
