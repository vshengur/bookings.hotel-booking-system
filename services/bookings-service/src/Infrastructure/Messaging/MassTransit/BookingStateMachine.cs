using BookingService.Infrastructure.UoW;
using Bookings.Common.ValueObjects;
using Bookings.Contracts;

using BookingService.Application;
using BookingService.Application.Commands;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;

using MassTransit;

using MediatR;

using Microsoft.Extensions.DependencyInjection;

using System;

namespace BookingService.Infrastructure.Messaging.MassTransit;

public class BookingStateMachine : MassTransitStateMachine<BookingState>
{
    public State AwaitingPayment { get; private set; } = default!;
    public State Reserved { get; private set; } = default!;
    public State Confirmed { get; private set; } = default!;
    public State Cancelled { get; private set; } = default!;
    public State Failed { get; private set; } = default!;

    public Schedule<BookingState, PaymentTimeoutExpired> PaymentTimeout { get; private set; } = default!;

    // Events
    public Event<CreateBooking> CreateBookingEvt { get; private set; } = default!;
    public Event<PaymentAuthorized> PaymentAuthorizedEvt { get; private set; } = default!;
    public Event<PaymentFailed> PaymentFailedEvt { get; private set; } = default!;
    public Event<PmsConfirmed> PmsConfirmedEvt { get; private set; } = default!;
    public Event<BookingCancellationRecorded> CancellationRecorded { get; private set; } = default!;
    public Event<CancelBooking> CancelBookingEvt { get; private set; } = default!;

    public BookingStateMachine()
    {
        InstanceState(x => x.CurrentState);

        Event(() => CreateBookingEvt, x =>
        {
            x.CorrelateById(m => m.Message.BookingId);
            x.InsertOnInitial = true;
            x.SetSagaFactory(ctx => new BookingState
            {
                CorrelationId = ctx.Message.BookingId,
                Created = DateTime.UtcNow
            });
        });
        Event(() => PaymentAuthorizedEvt, x =>
        {
            x.CorrelateById(m => m.Message.BookingId);
            x.OnMissingInstance(m => m.Redeliver(ConfigurePaymentRedelivery));
        });
        Event(() => PaymentFailedEvt, x =>
        {
            x.CorrelateById(m => m.Message.BookingId);
            x.OnMissingInstance(m => m.Redeliver(ConfigurePaymentRedelivery));
        });
        Event(() => PmsConfirmedEvt, x => x.CorrelateById(m => m.Message.BookingId));
        Event(() => CancellationRecorded, x =>
        {
            x.CorrelateById(m => m.Message.BookingId);
            x.OnMissingInstance(m => m.Redeliver(ConfigurePaymentRedelivery));
        });
        Event(() => CancelBookingEvt, x => x.CorrelateById(m => m.Message.BookingId));

        Schedule(() => PaymentTimeout, x => x.PaymentTimeoutTokenId, s =>
        {
            s.Received = e => e.CorrelateById(m => m.Message.BookingId);
        });

        Initially(
            When(CreateBookingEvt)
                .ThenAsync(async ctx =>
                {
                    var mediator = GetRequired<IMediator, CreateBooking>(ctx);

                    await mediator.Send(
                        new SetBookingStatusCommand(ctx.Saga.CorrelationId, BookingStatus.AwaitingPayment), ctx.CancellationToken);
                    var booking = await GetRequired<IBookingRepository, CreateBooking>(ctx)
                        .GetAsync(ctx.Saga.CorrelationId, ctx.CancellationToken)
                        ?? throw new BookingNotFoundException(ctx.Saga.CorrelationId);
                    ctx.Saga.PaymentDeadlineUtc = booking.PaymentDeadlineUtc;
                    // Creation already acquired inventory before persisting the booking.
                    // Reacquiring here could restore a room just released by cancellation.
                    await mediator.Send(
                        new CreatePaymentCommand(ctx.Saga.CorrelationId), ctx.CancellationToken);
                })
                .Schedule(PaymentTimeout, ctx => new PaymentTimeoutExpired(ctx.Saga.CorrelationId),
                    ctx => RemainingDelay(ctx.Saga.PaymentDeadlineUtc, DateTime.UtcNow))
                .TransitionTo(AwaitingPayment)
                .Catch<BookingAlreadyCancelledException>(cancelled => cancelled.TransitionTo(Cancelled))
                .Catch<Exception>(failure => failure
                    .ThenAsync(async ctx =>
                    {
                        var mediator = GetRequired<IMediator, CreateBooking>(ctx);
                        await mediator.Send(new SetBookingStatusCommand(ctx.Saga.CorrelationId, BookingStatus.Failed), ctx.CancellationToken);
                        await mediator.Send(new RefundPaymentCommand(ctx.Saga.CorrelationId), ctx.CancellationToken);
                    })
                    .TransitionTo(Failed))
        );

        // Outbox delivery is at least once. A replay must not reopen a booking.
        During(AwaitingPayment, Reserved, Confirmed, Ignore(CreateBookingEvt));
        During(Cancelled, Failed, Ignore(CreateBookingEvt));

        During(AwaitingPayment,
            When(PaymentAuthorizedEvt)
                .Then(ctx => {
                    ctx.Saga.PaymentRef = ctx.Message.PaymentProviderRef;
                    ctx.Saga.PaymentRefUpdated = DateTime.UtcNow;
                })
                .ThenAsync(async ctx =>
                {
                    var mediator = GetRequired<IMediator, PaymentAuthorized>(ctx);
                    await mediator.Send(new SetBookingStatusCommand(ctx.Saga.CorrelationId, BookingStatus.Reserved), ctx.CancellationToken);
                    await mediator.Send(new RequestPmsConfirmationCommand(ctx.Saga.CorrelationId), ctx.CancellationToken);
                })
                .Unschedule(PaymentTimeout)
                .TransitionTo(Reserved)
                // The HTTP transaction already released the room. Keep the saga
                // waiting for its durable cancellation event to own compensation.
                .Catch<BookingAlreadyCancelledException>(cancelled => cancelled.Then(_ => { })),

            When(PaymentFailedEvt)
                .ThenAsync(async ctx =>
                {
                    var mediator = GetRequired<IMediator, PaymentFailed>(ctx);
                    await mediator.Send(new SetBookingStatusCommand(ctx.Saga.CorrelationId, BookingStatus.Failed), ctx.CancellationToken);
                    await mediator.Send(new RefundPaymentCommand(ctx.Saga.CorrelationId), ctx.CancellationToken);
                })
                .Publish(ctx =>
                    new BookingCancelled(ctx.Saga.CorrelationId, ctx.Message.Error))
                .Unschedule(PaymentTimeout)
                .TransitionTo(Failed)
                .Catch<BookingAlreadyCancelledException>(cancelled => cancelled.Then(_ => { })),

            When(PaymentTimeout.Received)
                .IfElseAsync(async ctx =>
                {
                    // Older API cancellations and failed compensation may leave a scheduled message.
                    var repo = GetRequired<IBookingRepository>(ctx);
                    var current = await repo.GetAsync(ctx.Saga.CorrelationId, ctx.CancellationToken);
                    return current?.Status == BookingStatus.Cancelled;
                },
                terminal => terminal
                    .ThenAsync(ctx => GetRequired<IMediator>(ctx)
                        .Send(new RefundPaymentCommand(ctx.Saga.CorrelationId), ctx.CancellationToken))
                    .TransitionTo(Cancelled),
                pending => pending.IfElseAsync(async ctx =>
                {
                    var repo = GetRequired<IBookingRepository>(ctx);
                    var current = await repo.GetAsync(ctx.Saga.CorrelationId, ctx.CancellationToken);
                    return current?.Status == BookingStatus.Failed;
                },
                failed => failed.TransitionTo(Failed),
                active => active.ThenAsync(async ctx =>
                {
                    var mediator = GetRequired<IMediator>(ctx);
                    await mediator.Send(
                        new SetBookingStatusCommand(ctx.Saga.CorrelationId, BookingStatus.Expired),
                        ctx.CancellationToken);
                    await mediator.Send(new RefundPaymentCommand(ctx.Saga.CorrelationId), ctx.CancellationToken);
                })
                .Publish(ctx => new BookingCancelled(ctx.Saga.CorrelationId, "Payment timeout"))
                .TransitionTo(Cancelled)))
                .Catch<BookingAlreadyCancelledException>(cancelled => cancelled.Then(_ => { }))
        );

        During(Confirmed, Ignore(PmsConfirmedEvt));
        During(Reserved,
            When(PmsConfirmedEvt)
                .Then(ctx => {
                    ctx.Saga.PmsNumber = ctx.Message.PmsNumber;
                    ctx.Saga.PmsNumberUpdated = DateTime.UtcNow;
                })
                .ThenAsync(async ctx => {
                    var mediator = GetRequired<IMediator, PmsConfirmed>(ctx);
                    await mediator.Send(new SetBookingStatusCommand(ctx.Saga.CorrelationId, BookingStatus.Confirmed)
                        { PmsNumber = ctx.Message.PmsNumber }, ctx.CancellationToken);
                })
                .TransitionTo(Confirmed)
                .Catch<BookingAlreadyCancelledException>(cancelled => cancelled.Then(_ => { }))
        );

        // The HTTP cancellation already released inventory. Close the unpaid intent
        // from the durable cancellation event, including a payment racing cancellation.
        During(AwaitingPayment, Reserved, Confirmed,
            When(CancellationRecorded)
                .ThenAsync(ctx => GetRequired<IMediator, BookingCancellationRecorded>(ctx)
                    .Send(new RefundPaymentCommand(ctx.Saga.CorrelationId), ctx.CancellationToken))
                .Unschedule(PaymentTimeout)
                .TransitionTo(Cancelled));

        During(AwaitingPayment, Reserved, Confirmed,
            When(CancelBookingEvt)
                .ThenAsync(async ctx =>
                {
                    var mediator = GetRequired<IMediator, CancelBooking>(ctx);
                    await mediator.Send(new SetBookingStatusCommand(ctx.Saga.CorrelationId, BookingStatus.Cancelled, ctx.Message.Reason), ctx.CancellationToken);
                    await mediator.Send(new RefundPaymentCommand(ctx.Saga.CorrelationId), ctx.CancellationToken);
                })
                .Unschedule(PaymentTimeout)
                .TransitionTo(Cancelled)
        );

        During(Cancelled, Failed,
            Ignore(CancellationRecorded),
            Ignore(CancelBookingEvt),
            Ignore(PaymentFailedEvt),
            Ignore(PaymentAuthorizedEvt),
            Ignore(PmsConfirmedEvt),
            Ignore(PaymentTimeout.Received));

        During(Reserved, Confirmed,
            Ignore(PaymentTimeout.Received),
            Ignore(PaymentAuthorizedEvt),
            Ignore(PaymentFailedEvt));
    }

    // The provider can reply before the initial CreateBooking transaction commits
    // the saga to MongoDB. Let Hangfire redeliver without holding a consumer slot.
    private static void ConfigurePaymentRedelivery<T>(IMissingInstanceRedeliveryConfigurator<BookingState, T> retry)
        where T : class
    {
        retry.UseMessageScheduler = true;
        retry.Intervals(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3),
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30));
        retry.OnRedeliveryLimitReached(missing => missing.Fault());
    }

    // Overloads to support contexts with and without TData (Automatonymous BehaviorContext<TSaga> / BehaviorContext<TSaga,TData>)
    static T GetRequired<T>(BehaviorContext<BookingState> context) where T : notnull
    {
        var consume = context.GetPayload<ConsumeContext>();
        var provider = ResolveProvider(consume);
        return provider.GetRequiredService<T>();
    }

    static T GetRequired<T, TData>(BehaviorContext<BookingState, TData> context)
        where T : notnull
        where TData : class
    {
        var consume = context.GetPayload<ConsumeContext>();
        var provider = ResolveProvider(consume);
        return provider.GetRequiredService<T>();
    }

    static IServiceProvider ResolveProvider(ConsumeContext consume)
    {
        if (consume.TryGetPayload<IServiceProvider>(out var provider))
            return provider;
        if (consume.TryGetPayload<IServiceScope>(out var scope))
            return scope.ServiceProvider;
        throw new InvalidOperationException("IServiceProvider was not found in ConsumeContext payloads");
    }

    // The scheduler has second precision. Round up so a hold never expires early.
    public static TimeSpan RemainingDelay(DateTime deadline, DateTime now) =>
        TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling((deadline - now).TotalSeconds)));

    public record PaymentTimeoutExpired(Guid BookingId);
}
