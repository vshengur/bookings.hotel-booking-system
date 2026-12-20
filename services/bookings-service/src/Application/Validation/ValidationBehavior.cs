using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediatR;

namespace BookingService.Application.Validation;

public interface IRequestValidator<in TRequest>
{
    void Validate(TRequest request);
}

public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IRequestValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is BookingService.Application.Commands.IBookingCommand command)
        {
            if (command.BookingId == System.Guid.Empty) throw new InputValidationException("Booking id required");
            if (command is BookingService.Application.Commands.CancelBookingCommand cancel && string.IsNullOrWhiteSpace(cancel.Reason)) throw new InputValidationException("Cancellation reason is required");
            if (command is BookingService.Application.Commands.SetBookingStatusCommand status && (!System.Enum.IsDefined(status.Status) || status.Status is BookingService.Domain.Aggregates.Booking.BookingStatus.Created or BookingService.Domain.Aggregates.Booking.BookingStatus.Pending)) throw new InputValidationException("Invalid target status");
            if (command is BookingService.Application.Commands.SetBookingStatusCommand cancellation && cancellation.Status == BookingService.Domain.Aggregates.Booking.BookingStatus.Cancelled && string.IsNullOrWhiteSpace(cancellation.CancelReason)) throw new InputValidationException("Cancellation reason is required");
        }
        foreach (var validator in validators)
            validator.Validate(request);
        return next(cancellationToken);
    }
}
