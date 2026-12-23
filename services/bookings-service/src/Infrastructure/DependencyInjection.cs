using Bookings.Common.Events;

using BookingService.Application.Abstractions;
using BookingService.Application.Interfaces;
using BookingService.Infrastructure.Adapters;
using BookingService.Infrastructure.Adapters.Simulated;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Messaging.MassTransit;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.UoW;

using Hangfire;
using Hangfire.PostgreSql;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using MongoDB.Driver;

using System;

namespace BookingService.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var mongoConnection = configuration.GetConnectionString("Mongo") ?? "mongodb://localhost";
        services.AddSingleton<IMongoClient>(_ => new MongoClient(mongoConnection));

        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<InfrastructureAssemblyMarker>());

        services.AddTransient<MediatR.IPipelineBehavior<BookingService.Application.Commands.CreateBookingCommand, MediatR.Unit>, BookingRateBehavior>();
        services.AddTransient<MediatR.IPipelineBehavior<BookingService.Application.Commands.CreateBookingCommand, MediatR.Unit>, BookingCreationBehavior>();
        services.AddTransient<MediatR.IPipelineBehavior<BookingService.Application.Commands.SetBookingStatusCommand, MediatR.Unit>, BookingTransitionBehavior>();

        var paymentServiceUrl = configuration["PaymentService:Url"] ?? "http://localhost:5002";
        services.AddHttpClient<PaymentGatewayHttp>(client =>
        {
            client.BaseAddress = new Uri(paymentServiceUrl);
            if (configuration["BOOKING_SERVICE_KEY"] is { Length: > 0 } key) client.DefaultRequestHeaders.Add("X-Service-Key", key);
        });

        var roomServiceUrl = configuration["RoomService:Url"] ?? "http://localhost:8081";
        services.AddHttpClient<PropertyDirectory>(client =>
        {
            client.BaseAddress = new Uri(roomServiceUrl);
            client.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler
            { AllowAutoRedirect = false, UseCookies = false });
        services.AddScoped<StayRegister>();
        services.AddHttpClient<RoomServiceInventoryGateway>(client =>
        {
            client.BaseAddress = new Uri(roomServiceUrl);
            if (configuration["BOOKING_SERVICE_KEY"] is { Length: > 0 } key) client.DefaultRequestHeaders.Add("X-Service-Key", key);
        });

        // Gateways — payment via REST (payment-service has no gRPC server), PMS simulated
        services.AddScoped<IGuestSpending>(sp => sp.GetRequiredService<PaymentGatewayHttp>());
        services.AddScoped<IPaymentGateway>(sp => sp.GetRequiredService<PaymentGatewayHttp>());
        services.AddScoped<IPmsGateway, PmsGatewaySimulated>();
        services.AddScoped<IInventoryGateway>(sp => sp.GetRequiredService<RoomServiceInventoryGateway>());

        // ───── переменные окружения / .env ─────
        var postgresConnection = configuration.GetConnectionString("Postgres");

        // DbContext + репозиторий
        services.AddScoped<IBookingRepository, BookingRepository>();
        services.AddScoped<GuestErasure>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddHostedService<Jobs.InventoryRecoveryWorker>();

        services.AddDbContextFactory<BookingDbContext>(o => o
            .UseNpgsql(postgresConnection)
            .UseSnakeCaseNamingConvention(), lifetime: ServiceLifetime.Scoped);

        // MassTransit / RabbitMQ
        services.AddEventBus(configuration);
        
        // Hangfire
        services.AddHangfire(cfg =>
        {
            cfg.SetDataCompatibilityLevel(CompatibilityLevel.Version_170)
                .UseSimpleAssemblyNameTypeSerializer()
                .UseRecommendedSerializerSettings()
                .UsePostgreSqlStorage(
                    cf => cf.UseNpgsqlConnection(postgresConnection),
                    options: new PostgreSqlStorageOptions
                    {
                        QueuePollInterval = TimeSpan.FromSeconds(3),
                        PrepareSchemaIfNecessary = true,
                        SchemaName = "Hangfire"
                    })
                .WithJobExpirationTimeout(TimeSpan.FromHours(1000));
        }).AddHangfireServer(option =>
        {
            option.SchedulePollingInterval = TimeSpan.FromSeconds(1);
        });

        // domain events
        services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();

        return services;
    }
}
