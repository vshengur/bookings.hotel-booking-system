using System;

namespace PaymentService.Application.DTOs;

public sealed record CreatePaymentIntentResponse(
    Guid IntentId,
    Guid BookingId,
    long Amount,
    string Currency,
    string Status,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? GuestContact = null);
