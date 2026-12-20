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
    private record Rate(long RoomId, decimal BasePrice, string Currency);
    private record Room([property: JsonPropertyName("accommodation_type")] string AccommodationType);

    public async Task<Unit> Handle(CreateBookingCommand request, RequestHandlerDelegate<Unit> next, CancellationToken ct)
    {
        using var http = clients.CreateClient();
        var pricing = config["PricingService:Url"] ?? "http://pricing-service:5003";
        var rooms = config["RoomService:Url"] ?? "http://room-service:8083";
        var rates = await http.GetFromJsonAsync<Rate[]>($"{pricing}/api/pricing/active", ct)
            ?? throw new HttpRequestException("Missing pricing response");
        foreach (var item in request.Items)
        {
            var rate = rates.FirstOrDefault(r => r.RoomId == item.RoomId);
            if (rate == null && config.GetValue<bool>("PricingService:AllowTestRates"))
            {
                var room = await http.GetFromJsonAsync<Room>($"{rooms}/api/rooms/{item.RoomId}", ct);
                var amount = room?.AccommodationType switch
                {
                    "villa" => 350,
                    "entire_accommodation" => 200,
                    "room" => 100,
                    _ => throw new BusinessRuleException("Unknown accommodation type")
                };
                rate = new Rate(item.RoomId, amount, "EUR");
            }
            if (rate == null || rate.BasePrice != item.PricePerNight.Amount || rate.Currency != item.PricePerNight.Currency)
                throw new BusinessRuleException("Room rate unavailable or changed. Refresh the booking.");
        }
        return await next(ct);
    }
}
