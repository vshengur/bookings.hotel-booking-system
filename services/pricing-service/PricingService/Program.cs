using Prometheus;
using Serilog;
using PricingService.Application;
using PricingService.Infrastructure;
using PricingService.Middleware;
using PricingService.Services;
using PricingService.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Configure Serilog
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File("logs/pricing-service-.log", rollingInterval: RollingInterval.Day)
    .CreateLogger();

builder.Host.UseSerilog();

// Add services to the container
builder.Services.AddHttpClient("catalogue", client => client.Timeout = TimeSpan.FromSeconds(5))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<RateAccessFilter>();
builder.Services.AddControllers();
builder.Services.AddOpenApi();

// Add gRPC
builder.Services.AddGrpc();
builder.Services.AddGrpcReflection();

// Add application and infrastructure services
builder.Services.AddApplicationServices();
builder.Services.AddInfrastructureServices(builder.Configuration);

// Add health checks
builder.Services.AddHealthChecks();

var app = builder.Build();

// Opt-in for local deployments; production migrations should be run separately.
if (builder.Configuration.GetValue<bool>("Database:AutoMigrate"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<PricingDbContext>().Database.Migrate();
}

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Use Serilog request logging
app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

// Prometheus metrics middleware
app.UseMetricServer();
app.UseHttpMetrics();

app.UseRouting();
app.UseMiddleware<CatalogueAccessMiddleware>();
app.UseAuthorization();

app.MapControllers();
app.MapGrpcService<PricingGrpcService>();
app.MapHealthChecks("/health");

// Enable gRPC reflection in development
if (app.Environment.IsDevelopment())
{
    app.MapGrpcReflectionService();
}

Log.Information("Pricing Service starting...");

app.Run();
