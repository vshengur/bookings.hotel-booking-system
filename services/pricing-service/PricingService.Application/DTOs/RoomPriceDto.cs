namespace PricingService.Application.DTOs;

/// <summary>
/// DTO for RoomPrice entity
/// </summary>
public class RoomPriceDto
{
    public long Revision { get; set; }
    public IReadOnlyList<RatePeriod> Periods { get; set; } = [];
    public long Id { get; set; }
    public long RoomId { get; set; }
    public string RoomType { get; set; } = string.Empty;
    public decimal BasePrice { get; set; }
    public string Currency { get; set; } = "EUR";
    public DateTime ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public bool IsActive { get; set; }
}

public class CreateRoomPriceRequest
{
    public long RoomId { get; set; }
    public string RoomType { get; set; } = string.Empty;
    public decimal BasePrice { get; set; }
    public string Currency { get; set; } = "EUR";
    public DateTime ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
}

public class UpdateRoomPriceRequest
{
    public decimal BasePrice { get; set; }
    public DateTime ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public bool IsActive { get; set; }
}

public record RatePeriod(DateOnly Start, DateOnly End, decimal Amount);

public sealed class CalendarChange
{
    public DateOnly Start { get; init; }
    public DateOnly End { get; init; }
    public required decimal? Amount { get; init; }
    public required long Revision { get; init; }
}

public sealed record RequestedRate(long RoomId, decimal BasePrice);

public sealed record BaseRateBatch(long[]? RoomIds, decimal? BasePrice, RequestedRate[]? Rates)
{
    public RequestedRate[] ResolveRates() => (RoomIds, BasePrice, Rates) switch
    {
        ({ Length: > 0 and <= 100 } ids, decimal amount, null) =>
            ids.Select(id => new RequestedRate(id, amount)).ToArray(),
        (null, null, { Length: > 0 and <= 100 } rates) when rates.All(r => r is not null) => rates,
        _ => []
    };


    [System.Text.Json.Serialization.JsonIgnore]
    public RateUnit[] VerifiedRooms { get; set; } = [];
}

public sealed record RateUnit(long Id, string RoomType);
