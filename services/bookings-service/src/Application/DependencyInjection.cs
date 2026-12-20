using BookingService.Application.Handlers;
using BookingService.Application.Profiles;
using BookingService.Application.Validation;
using BookingService.Application.Commands;
using BookingService.Domain.Aggregates.Booking;

using Microsoft.Extensions.DependencyInjection;

using System;

namespace BookingService.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, string? holdMinutes = null)
    {
        services.AddSingleton(HoldPeriod.Parse(holdMinutes));
        // AutoMapper – собираем все профили из сборки Application
        services.AddAutoMapper(_ => { }, typeof(BookingProfile).Assembly);

        services.AddSingleton(TimeProvider.System);
        services.AddTransient<IRequestValidator<CreateBookingCommand>, CreateBookingValidator>();
        services.AddMediatR(cfg => { cfg.RegisterServicesFromAssemblyContaining<ApplicationAssemblyMarker>(); cfg.AddOpenBehavior(typeof(ValidationBehavior<,>)); });

        return services;
    }
}
