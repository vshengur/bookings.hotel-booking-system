using Bookings.Common.Exceptions;
namespace BookingService.Application.Validation;
public sealed class InputValidationException(string message) : BusinessRuleException(message);
