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
builder.Services.AddHttpClient();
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
app.Use(async (context, next) =>
{
    var action = context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>();
    if (action?.ControllerName == "PricingRules" ||
        (action?.ControllerName == "Pricing" && !HttpMethods.IsGet(context.Request.Method) &&
         !string.Equals(action.AttributeRouteInfo?.Template, "api/Pricing/calculate", StringComparison.OrdinalIgnoreCase)))
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://auth-service:8080/validate-admin");
        request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
        var client = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient();
        using var response = await client.SendAsync(request, context.RequestAborted);
        if (response.StatusCode != System.Net.HttpStatusCode.NoContent) { context.Response.StatusCode = 403; return; }
    }
    await next();
});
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
