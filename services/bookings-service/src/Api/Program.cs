using System;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using BookingService.Application;
using Bookings.Guests;
using BookingService.Infrastructure;
using BookingService.Infrastructure.Config;
using BookingService.Infrastructure.Persistence;
using BookingService.Api.Middleware;

using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

using Hangfire;

using HealthChecks.UI.Client;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Serilog;

using System.Collections.Generic;
using System.Net;

// MongoDB driver 3.x requires an explicit GUID representation.
// Register it globally before any MongoDB code runs.
BsonSerializer.TryRegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails(opt =>
{
    opt.CustomizeProblemDetails = ctx =>
    {
        ctx.ProblemDetails.Instance =
            $"{ctx.HttpContext.Request.Method} {ctx.HttpContext.Request.Path}";

        var activity = ctx.HttpContext.Features.Get<IHttpActivityFeature>()?.Activity;

        ctx.ProblemDetails.Extensions.TryAdd("requestId", ctx.HttpContext.TraceIdentifier);
        ctx.ProblemDetails.Extensions.TryAdd("tracrId", activity?.Id);
    };
});

builder.Host.UseSerilogConfig();

// ───── Слои ─────
builder.Services
    .AddApplication(builder.Configuration["Booking:HoldMinutes"])
    .AddInfrastructure(builder.Configuration);

// Validate booking requests through auth-service
builder.Services.AddHttpClient();
builder.Services.AddGuestDirectory(builder.Configuration["GUEST_SERVICE_KEY"]);
// Controllers
builder.Services.AddControllers()
    .AddJsonOptions(o =>
        o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseSerilogRequestLogging();
app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// ───── применяем миграции ─────
using (var scope = app.Services.CreateScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BookingDbContext>>();
    var ctx = await factory.CreateDbContextAsync();
    ctx.Database.Migrate();
}

app.UseRouting();
app.Use(async (context, next) =>
{
    if (context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>() != null)
    {
        var bearer = context.Request.Headers.Authorization.ToString();
        if (!bearer.StartsWith("Bearer ", StringComparison.Ordinal)) { context.Response.StatusCode = 401; return; }
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://auth-service:8080/validate-token");
        request.Headers.TryAddWithoutValidation("Authorization", bearer);
        if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/internal/guests/me/closure")
            request.Headers.Add("X-Erasure-Scope", "closure");
        var client = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient();
        using var response = await client.SendAsync(request, context.RequestAborted);
        if (response.StatusCode != HttpStatusCode.OK) { context.Response.StatusCode = 401; return; }
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(context.RequestAborted));
        var claims = json.RootElement.GetProperty("claims");
        if (!Guid.TryParse(claims.GetProperty("sub").GetString(), out var guestId) || guestId == Guid.Empty)
        { context.Response.StatusCode = 401; return; }
        var identity = new ClaimsIdentity("auth-service");
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, guestId.ToString()));
        identity.AddClaim(new Claim(ClaimTypes.Role, claims.GetProperty("role").GetString() ?? ""));
        context.User = new ClaimsPrincipal(identity);
    }
    await next();
});
app.UseAuthorization();

app.MapControllers();
app.MapHangfireDashboard("/hangfire");

app.UseHealthChecks("/health", new HealthCheckOptions { ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse });

app.Run();
