using System;
namespace BookingService.Application.Interfaces;
public sealed class BookingNotFoundException(Guid id) : Exception($"Booking {id} not found");
