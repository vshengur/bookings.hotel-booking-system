using System;
namespace BookingService.Application.Commands;
public interface IBookingCommand { Guid BookingId { get; } }
