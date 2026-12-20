using Hangfire;
using Bookings.Guests;

using Microsoft.EntityFrameworkCore;

using PaymentService.API.Middleware;
using PaymentService.API.Services;
using PaymentService.Application;
using PaymentService.Application.Configuration;
using PaymentService.Infrastructure;
using PaymentService.Infrastructure.Persistence;

using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) =>
    cfg.ReadFrom.Configuration(ctx.Configuration)
       .Enrich.FromLogContext());

var connStr = builder.Configuration.GetConnectionString("Db")
           ?? builder.Configuration.GetConnectionString("Default");

if (string.IsNullOrWhiteSpace(connStr))
{
    throw new InvalidOperationException(
        "Connection string is not configured. " +
        "Please set 'ConnectionStrings:Db' in appsettings.json or environment variable 'ConnectionStrings__Db'");
}

var availabilityService = builder.Configuration["AvailabilityGrpc:Address"] ?? "http://availability:5001";

builder.Services.Configure<PaymentSettings>(
    builder.Configuration.GetSection(PaymentSettings.SectionName));

builder.Services.Configure<PspSettings>(
    builder.Configuration.GetSection(PspSettings.SectionName));

builder.Services.Configure<RabbitMqSettings>(
    builder.Configuration.GetSection(RabbitMqSettings.SectionName));

var rabbitMq = builder.Configuration
    .GetSection(RabbitMqSettings.SectionName)
    .Get<RabbitMqSettings>() ?? new RabbitMqSettings();

var isTesting = builder.Environment.IsEnvironment("Testing");

builder.Services
    .AddApplication()
    .AddInfrastructure(connStr, rabbitMq, availabilityService, isTesting);

builder.Services.AddScoped<IPaymentIntentService, PaymentIntentService>();
builder.Services.AddScoped<PaymentOutcomeService>();
builder.Services.AddHostedService<WebhookOutboxWorker>();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHttpClient();
builder.Services.AddGuestDirectory(builder.Configuration["GUEST_SERVICE_KEY"]);
var app = builder.Build();

app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (!isTesting)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
    db.Database.Migrate();
}

app.MapControllers();

if (!isTesting)
{
    app.MapHangfireDashboard("/hangfire");
}

app.Run();

public partial class Program;
