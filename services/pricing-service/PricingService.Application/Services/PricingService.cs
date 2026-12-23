using System.Text.Json;
using Microsoft.Extensions.Logging;
using PricingService.Application.DTOs;
using PricingService.Domain.Entities;
using PricingService.Domain.Interfaces;

namespace PricingService.Application.Services;

/// <summary>
/// Service implementation for pricing operations
/// </summary>
public class PricingService : IPricingService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IEnumerable<IPricingStrategy> _strategies;
    private readonly ILogger<PricingService> _logger;

    public PricingService(
        IUnitOfWork unitOfWork,
        IEnumerable<IPricingStrategy> strategies,
        ILogger<PricingService> logger)
    {
        _unitOfWork = unitOfWork;
        _strategies = strategies;
        _logger = logger;
    }

    public async Task<PriceCalculationResponse> CalculatePriceAsync(
        PriceCalculationRequest request,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Calculating price for RoomId: {RoomId}, CheckIn: {CheckIn}, CheckOut: {CheckOut}",
            request.RoomId, request.CheckIn, request.CheckOut);

        if (request.RoomId <= 0) throw new ArgumentException("Room ID must be positive");
        var nights = (request.CheckOut.Date - request.CheckIn.Date).Days;
        if (nights is <= 0 or > 3660)
        {
            throw new ArgumentException("Select between 1 and 3660 nights");
        }

        // Get base price
        var roomPrice = await _unitOfWork.RoomPrices.GetByRoomIdAsync(request.RoomId, cancellationToken);
        if (roomPrice == null)
        {
            _logger.LogWarning("Room price not found for RoomId: {RoomId}", request.RoomId);
            throw new KeyNotFoundException($"Room price not found for RoomId: {request.RoomId}");
        }

        if (!roomPrice.IsActive)
        {
            _logger.LogWarning("Room price is not active for RoomId: {RoomId}", request.RoomId);
            throw new PricingConflictException($"Room price is not active for RoomId: {request.RoomId}");
        }


        // Published amounts are final. Strategy simulations must never change checkout prices.
        if (!request.SimulateStrategies)
        {
            var start = DateOnly.FromDateTime(request.CheckIn);
            var amounts = Enumerable.Repeat(roomPrice.BasePrice, nights).ToArray();
            var periods = ReadPeriods(roomPrice);
            foreach (var period in periods)
            {
                var from = Math.Max(0, period.Start.DayNumber - start.DayNumber);
                var until = Math.Min(nights, period.End.DayNumber - start.DayNumber);
                if (until > from) Array.Fill(amounts, period.Amount, from, until - from);
            }
            var sum = amounts.Sum();
            return new PriceCalculationResponse
            {
                RoomId = roomPrice.RoomId, RoomType = roomPrice.RoomType, Currency = roomPrice.Currency,
                CheckIn = request.CheckIn, CheckOut = request.CheckOut, Nights = nights,
                BasePrice = roomPrice.BasePrice, NightlyAmounts = amounts, TotalPrice = sum,
                FinalPrice = sum / nights, CalculatedAt = DateTime.UtcNow
            };
        }

        // Create pricing context
        var context = new PricingContext
        {
            RoomId = request.RoomId,
            RoomType = request.RoomType,
            Nights = nights,
            CheckIn = request.CheckIn,
            CheckOut = request.CheckOut,
            Occupancy = request.Occupancy,
            PromoCode = request.PromoCode
        };

        // Apply strategies and calculate final price
        var basePrice = roomPrice.BasePrice;
        var finalPrice = basePrice;
        var appliedRules = new List<AppliedRuleDto>();

        // Select the best applicable strategy
        var applicableStrategy = _strategies
            .Where(s => s.IsApplicable(context))
            .OrderByDescending(s => GetStrategyPriority(s.StrategyName))
            .FirstOrDefault();

        if (applicableStrategy != null)
        {
            var strategyPrice = applicableStrategy.CalculatePrice(basePrice, request.CheckIn, request.CheckOut, context);
            var priceImpact = strategyPrice - (basePrice * nights);

            appliedRules.Add(new AppliedRuleDto
            {
                RuleName = applicableStrategy.StrategyName,
                RuleType = applicableStrategy.StrategyName,
                PriceImpact = priceImpact,
                Multiplier = strategyPrice / (basePrice * nights)
            });

            finalPrice = strategyPrice / nights; // Average price per night
        }

        var totalPrice = finalPrice * nights;

        _logger.LogInformation("Price calculated - BasePrice: {BasePrice}, FinalPrice: {FinalPrice}, TotalPrice: {TotalPrice}",
            basePrice, finalPrice, totalPrice);

        return new PriceCalculationResponse
        {
            RoomId = request.RoomId,
            RoomType = request.RoomType,
            BasePrice = basePrice,
            FinalPrice = finalPrice,
            TotalPrice = totalPrice,
            Currency = roomPrice.Currency,
            Nights = nights,
            CheckIn = request.CheckIn,
            CheckOut = request.CheckOut,
            AppliedRules = appliedRules,
            CalculatedAt = DateTime.UtcNow
        };
    }

    public async Task<RoomPriceDto?> GetRoomPriceAsync(long roomId, CancellationToken cancellationToken = default)
    {
        var roomPrice = await _unitOfWork.RoomPrices.GetByRoomIdAsync(roomId, cancellationToken);
        return roomPrice != null ? MapToDto(roomPrice) : null;
    }

    public async Task<IEnumerable<RoomPriceDto>> GetAllActivePricesAsync(CancellationToken cancellationToken = default)
    {
        var prices = await _unitOfWork.RoomPrices.GetAllActiveAsync(cancellationToken);
        return prices.Select(MapToDto);
    }

    public async Task CreateMissingRatesAsync(RateUnit[] rooms, RequestedRate[] rates, CancellationToken cancellationToken)
    {
        var ids = rooms.Select(r => r.Id).Distinct().ToArray();
        if (rooms.Length is < 1 or > 100 || ids.Length != rooms.Length ||
            rooms.Any(r => r.Id <= 0 || string.IsNullOrWhiteSpace(r.RoomType)))
            throw new ArgumentException("Select up to 100 distinct rooms.");
        var amounts = rates.ToDictionary(r => r.RoomId, r => r.BasePrice);
        if (amounts.Count != rooms.Length || !ids.All(amounts.ContainsKey))
            throw new ArgumentException("Each verified room requires exactly one price.");
        foreach (var amount in amounts.Values) ValidateAmount(amount);
        if (await _unitOfWork.RoomPrices.AnyActiveAsync(ids, cancellationToken))
            throw new PricingConflictException("A selected room already has an active rate.");

        var now = DateTime.UtcNow;
        foreach (var room in rooms)
        {
            await _unitOfWork.RoomPrices.AddAsync(new RoomPrice
            {
                RoomId = room.Id, RoomType = room.RoomType, BasePrice = amounts[room.Id], Currency = "EUR",
                ValidFrom = now, IsActive = true, CreatedAt = now, UpdatedAt = now
            }, cancellationToken);
        }
        // Одна транзакция EF. Уникальный индекс защищает и от параллельного создания тарифа.
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<RoomPriceDto> CreateRoomPriceAsync(
        CreateRoomPriceRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRate(request.BasePrice, request.ValidFrom, request.ValidTo);
        if (request.RoomId <= 0 || string.IsNullOrWhiteSpace(request.RoomType) || request.RoomType.Length > 50 ||
            request.Currency is not { Length: 3 } || !request.Currency.All(char.IsAsciiLetterUpper))
            throw new ArgumentException("A room, room type and uppercase currency code are required.");
        if (await _unitOfWork.RoomPrices.GetByRoomIdAsync(request.RoomId, cancellationToken) != null)
            throw new PricingConflictException("This room already has an active rate.");
        var roomPrice = new RoomPrice
        {
            RoomId = request.RoomId,
            RoomType = request.RoomType,
            BasePrice = request.BasePrice,
            Currency = request.Currency,
            ValidFrom = request.ValidFrom,
            ValidTo = request.ValidTo,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        var created = await _unitOfWork.RoomPrices.AddAsync(roomPrice, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Created room price for RoomId: {RoomId}", request.RoomId);

        return MapToDto(created);
    }

    public async Task<RoomPriceDto?> UpdateRoomPriceAsync(
        long id,
        UpdateRoomPriceRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRate(request.BasePrice, request.ValidFrom, request.ValidTo);
        var roomPrice = await _unitOfWork.RoomPrices.GetByIdAsync(id, cancellationToken);
        if (roomPrice == null)
        {
            return null;
        }

        roomPrice.Revision++;
        roomPrice.BasePrice = request.BasePrice;
        roomPrice.ValidFrom = request.ValidFrom;
        roomPrice.ValidTo = request.ValidTo;
        roomPrice.IsActive = request.IsActive;
        roomPrice.UpdatedAt = DateTime.UtcNow;

        await _unitOfWork.RoomPrices.UpdateAsync(roomPrice, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Updated room price Id: {Id}", id);

        return MapToDto(roomPrice);
    }

    private static void ValidateRate(decimal amount, DateTime from, DateTime? to)
    {
        ValidateAmount(amount);
        if (from == default || from.Kind != DateTimeKind.Utc ||
            (to.HasValue && (to.Value.Kind != DateTimeKind.Utc || to.Value <= from)))
            throw new ArgumentException("Provide a valid UTC rate period.");
    }

    private static void ValidateAmount(decimal amount)
    {
        if (amount is <= 0 or > 99999999.99m || decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Nightly rate must be positive with at most two decimal places.");
    }

    private static RatePeriod[] ReadPeriods(RoomPrice price) =>
        price.CalendarJson is null ? [] : JsonSerializer.Deserialize<RatePeriod[]>(price.CalendarJson)!;

    public async Task<RoomPriceDto> ChangeCalendarAsync(long id, CalendarChange change, CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (change.Start < today || change.End <= change.Start)
            throw new ArgumentException("Choose a current or future range of nights.");
        if (change.Amount is decimal amount) ValidateAmount(amount);

        var price = await _unitOfWork.RoomPrices.GetByIdAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException("Room price not found.");
        if (!price.IsActive || price.Revision != change.Revision)
            throw new PricingConflictException("Rate changed. Refresh the calendar.");

        // A range assignment replaces only the selected nights. Keep both outer fragments.
        var ranges = new List<RatePeriod>();
        foreach (var p in ReadPeriods(price).Where(p => p.End > today))
        {
            if (p.End <= change.Start || p.Start >= change.End) ranges.Add(p);
            else
            {
                if (p.Start < change.Start) ranges.Add(p with { End = change.Start });
                if (p.End > change.End) ranges.Add(p with { Start = change.End });
            }
        }
        if (change.Amount is decimal custom) ranges.Add(new(change.Start, change.End, custom));

        var merged = new List<RatePeriod>();
        foreach (var p in ranges.OrderBy(p => p.Start))
        {
            if (merged.Count > 0 && merged[^1].End == p.Start && merged[^1].Amount == p.Amount)
                merged[^1] = merged[^1] with { End = p.End };
            else merged.Add(p);
        }
        price.CalendarJson = JsonSerializer.Serialize(merged);
        price.Revision++;
        price.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToDto(price);
    }

    public async Task<bool> DeleteRoomPriceAsync(long id, CancellationToken cancellationToken = default)
    {
        var roomPrice = await _unitOfWork.RoomPrices.GetByIdAsync(id, cancellationToken);
        if (roomPrice == null)
        {
            return false;
        }

        await _unitOfWork.RoomPrices.DeleteAsync(id, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Deleted room price Id: {Id}", id);

        return true;
    }

    private static RoomPriceDto MapToDto(RoomPrice entity)
    {
        return new RoomPriceDto
        {
            Id = entity.Id,
            Revision = entity.Revision,
            Periods = ReadPeriods(entity),
            RoomId = entity.RoomId,
            RoomType = entity.RoomType,
            BasePrice = entity.BasePrice,
            Currency = entity.Currency,
            ValidFrom = entity.ValidFrom,
            ValidTo = entity.ValidTo,
            IsActive = entity.IsActive
        };
    }

    private int GetStrategyPriority(string strategyName)
    {
        // Define strategy priority (higher number = higher priority)
        return strategyName switch
        {
            "Promotional" => 5,  // Highest priority
            "Dynamic" => 4,
            "Seasonal" => 3,
            "Weekend" => 2,
            "Base" => 1,  // Lowest priority (fallback)
            _ => 0
        };
    }
}
