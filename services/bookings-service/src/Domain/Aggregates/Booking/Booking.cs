using Bookings.Common;
using Bookings.Common.Exceptions;
using Bookings.Common.ValueObjects;

using BookingService.Domain.Events;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace BookingService.Domain.Aggregates.Booking;

public sealed class BookingAlreadyCancelledException() : BusinessRuleException("Booking is already cancelled");

public sealed class Booking : Entity, IAggregateRoot
{
    private readonly List<BookingLineItem> _items = [];

    public Guid Id { get; private set; }
    public Guid GuestId { get; private set; }
    public DateOnly CheckInDate { get; private set; }
    public DateOnly CheckOutDate { get; private set; }
    public BookingStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public int HoldMinutes { get; private set; }
    public DateTime PaymentDeadlineUtc => CreatedAtUtc.AddMinutes(HoldMinutes);
    public DateTime? ConfirmedAtUtc { get; private set; }
    public DateTime? CheckedInAtUtc { get; private set; }
    public DateTime? CheckedOutAtUtc { get; private set; }
    public Guid? CheckedInBy { get; private set; }
    public Guid? CheckedOutBy { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public IReadOnlyCollection<BookingLineItem> Items => new ReadOnlyCollection<BookingLineItem>(_items);
    public Money TotalPrice => _items.Aggregate(Money.Zero(_items.FirstOrDefault()?.PricePerNight.Currency ?? "EUR"),
        (acc, li) => acc + new Money(li.SubtotalAmount, li.PricePerNight.Currency));

    private Booking() { } // ��� ORM

    private Booking(Guid id, Guid guestId, DateOnly checkIn, DateOnly checkOut, HoldPeriod? hold)
        :base()
    {
        Id = id;
        GuestId = guestId;
        CheckInDate = checkIn;
        CheckOutDate = checkOut;
        Status = BookingStatus.Created;
        // Match PostgreSQL's microsecond precision before contacting room-service.
        var now = DateTime.UtcNow;
        CreatedAtUtc = now.AddTicks(-(now.Ticks % 10));
        HoldMinutes = hold?.Minutes ?? HoldPeriod.DefaultMinutes;

        AddEvent(new BookingCreatedDomainEvent(Id, GuestId, CheckInDate, CheckOutDate));
    }

    // Factory-�����
    public static Booking Create(Guid bookingId, Guid guestId, DateOnly checkIn, DateOnly checkOut, HoldPeriod? hold = null)
    {
        if (checkIn >= checkOut)
            throw new BusinessRuleException("Check-out must be after check-in");
        if (bookingId == Guid.Empty) throw new BusinessRuleException("Booking id required");
        if (guestId == Guid.Empty) throw new BusinessRuleException("Guest id required");

        return new Booking(bookingId, guestId, checkIn, checkOut, hold);
    }

    public void AddLineItem(long roomId, int adults, int children, int nights, Money pricePerNight, decimal[]? nightlyAmounts = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(roomId);

        ArgumentOutOfRangeException.ThrowIfNegative(adults);
        ArgumentOutOfRangeException.ThrowIfNegative(children);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(nights);
        if (adults == 0 && children == 0) throw new BusinessRuleException("Room must have at least one guest");

        ValidateLineItemPrice(roomId, pricePerNight, nights, nightlyAmounts);

        _items.Add(new BookingLineItem(Id, roomId, adults, children, nights, pricePerNight, nightlyAmounts));
    }

    public static void ValidateLineItemPrice(long roomId, Money pricePerNight, int nights, decimal[]? nightlyAmounts)
    {
        ArgumentNullException.ThrowIfNull(pricePerNight);
        if (pricePerNight.Amount <= 0) throw new BusinessRuleException($"Room {roomId} must have a positive nightly price");
        if (string.IsNullOrWhiteSpace(pricePerNight.Currency)) throw new BusinessRuleException($"Room {roomId} must have a currency");
        if (nightlyAmounts != null && (nightlyAmounts.Length != nights || nightlyAmounts.Length == 0 ||
            nightlyAmounts.Any(a => a <= 0 || a > 99999999.99m || decimal.Round(a, 2) != a)))
            throw new BusinessRuleException("Provide a positive amount in cents precision for each night.");
    }

    public bool CanCheckIn(DateOnly today) => Status == BookingStatus.Confirmed &&
        CheckedInAtUtc == null && CheckInDate <= today && today < CheckOutDate;

    public bool CanCheckOut(DateOnly today) => Status == BookingStatus.Confirmed &&
        CheckedInAtUtc != null && CheckedOutAtUtc == null && today >= CheckOutDate;

    public void RegisterStay(bool arrival, Guid staff, DateTime utc)
    {
        var today = DateOnly.FromDateTime(utc);
        if (staff == Guid.Empty || utc.Kind != DateTimeKind.Utc)
            throw new BusinessRuleException("Staff identity and UTC time are required.");
        if (arrival)
        {
            if (!CanCheckIn(today)) throw new BusinessRuleException("Check-in requires a confirmed stay within its dates.");
            CheckedInAtUtc = utc;
            CheckedInBy = staff;
        }
        else
        {
            if (!CanCheckOut(today)) throw new BusinessRuleException("Check-out requires an arrival and the scheduled departure date.");
            CheckedOutAtUtc = utc;
            CheckedOutBy = staff;
        }
    }

    // Validate before performing external inventory operations, and also enforce it on direct domain calls.
    public void ValidateTransition(BookingStatus target, string? reason = null)
    {
        if (target == BookingStatus.Cancelled && CheckedInAtUtc.HasValue)
            throw new BusinessRuleException("A stay cannot be cancelled after check-in.");
        if (Status == BookingStatus.Cancelled && target != Status)
            throw new BookingAlreadyCancelledException();
        if (Status is BookingStatus.Expired or BookingStatus.Failed && target != Status)
            throw new BusinessRuleException("A terminal booking cannot change status");
        if (Status == BookingStatus.Confirmed && target is not (BookingStatus.Cancelled or BookingStatus.Confirmed))
            throw new BusinessRuleException("A confirmed booking can only be cancelled");
        if (target == BookingStatus.Cancelled && string.IsNullOrWhiteSpace(reason))
            throw new BusinessRuleException("Cancellation reason is required");
        if (target == Status) return;
        if (target is BookingStatus.Created or BookingStatus.Pending || !Enum.IsDefined(target))
            throw new BusinessRuleException("Unsupported booking status transition");
        if (target == BookingStatus.AwaitingPayment && Status != BookingStatus.Created)
            throw new BusinessRuleException("Booking must be Created to perform this operation.");
        if (target == BookingStatus.Reserved && Status != BookingStatus.AwaitingPayment)
            throw new BusinessRuleException("Booking must be AwaitingPayment to perform this operation.");
        if (target == BookingStatus.Expired && Status != BookingStatus.AwaitingPayment)
            throw new BusinessRuleException("Only a booking awaiting payment can expire");
        if (target == BookingStatus.Failed && Status is not (BookingStatus.Created or BookingStatus.AwaitingPayment or BookingStatus.Reserved))
            throw new BusinessRuleException("Booking cannot fail in its current state");
        if (target == BookingStatus.Confirmed && Status != BookingStatus.Reserved)
            throw new BusinessRuleException("Only a reserved booking can be confirmed");
    }

    public void ValidateCancellationRequest(string reason)
    {
        if (Status == BookingStatus.Cancelled)
            throw new BusinessRuleException("Booking is already finalised");
        ValidateTransition(BookingStatus.Cancelled, reason);
    }

    public void MarkAwaitingPayment()
    {
        ValidateTransition(BookingStatus.AwaitingPayment);
        if (Status == BookingStatus.AwaitingPayment) return;
        Status = BookingStatus.AwaitingPayment;
        AddEvent(new BookingPendingPaymentDomainEvent(Id));
    }

    public void MarkReserved()
    {
        ValidateTransition(BookingStatus.Reserved);
        if (Status == BookingStatus.Reserved) return;
        Status = BookingStatus.Reserved;
        AddEvent(new BookingReservedDomainEvent(Id));
    }

    public void MarkConfirmed()
    {
        ValidateTransition(BookingStatus.Confirmed);
        if (Status == BookingStatus.Confirmed) return;
        Status = BookingStatus.Confirmed;
        ConfirmedAtUtc = DateTime.UtcNow;
        AddEvent(new BookingConfirmedDomainEvent(Id));
    }

    public void MarkCancelled(string reason)
    {
        ValidateCancellationRequest(reason);

        Status = BookingStatus.Cancelled;
        CancelledAtUtc = DateTime.UtcNow;
        AddEvent(new BookingCancelledDomainEvent(Id, reason));
    }

    public void MarkFailed()
    {
        ValidateTransition(BookingStatus.Failed);
        if (Status == BookingStatus.Failed) return;
        Status = BookingStatus.Failed;
        AddEvent(new BookingFailedDomainEvent(Id));
    }

    public void MarkExpired()
    {
        ValidateTransition(BookingStatus.Expired);
        if (Status == BookingStatus.Expired) return;
        Status = BookingStatus.Expired;
        AddEvent(new BookingExpiredDomainEvent(Id));
    }

}
