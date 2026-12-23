using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using PricingService.Application.DTOs;
using PricingService.Domain.Interfaces;

namespace PricingService.Middleware;

public sealed class CatalogueAccessMiddleware(RequestDelegate next)
{
    internal static readonly object Manager = new();
    private sealed record Identity(string Role, Guid Sub);

    internal static async Task<HttpResponseMessage> CheckAsync(HttpContext context, string url, long[]? ids = null)
    {
        var client = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("catalogue");
        using var request = new HttpRequestMessage(ids == null ? HttpMethod.Get : HttpMethod.Post, url);
        if (ids != null) request.Content = JsonContent.Create(ids);
        request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
        return await client.SendAsync(request, context.RequestAborted);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        if (action?.ControllerName == "PricingRules" ||
            (action?.ControllerName == "Pricing" && !HttpMethods.IsGet(context.Request.Method) &&
             action.ActionName != "CalculatePrice"))
        {
            try
            {
                using var response = await CheckAsync(context, "http://auth-service:8080/validate-catalogue");
                if (!response.IsSuccessStatusCode)
                {
                    context.Response.StatusCode = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? 403 : 503;
                    return;
                }
                var user = await response.Content.ReadFromJsonAsync<Identity>(context.RequestAborted);
                if (user is not { Sub: var id } || id == Guid.Empty) { context.Response.StatusCode = 403; return; }
                if (user.Role != "admin")
                {
                    if (user.Role != "manager" || !action.FilterDescriptors.Any(f =>
                        f.Filter is ServiceFilterAttribute { ServiceType: var type } && type == typeof(RateAccessFilter)))
                    {
                        context.Response.StatusCode = 403;
                        return;
                    }
                    context.Items[Manager] = true;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                context.Response.StatusCode = 503;
                return;
            }
        }
        await next(context);
    }
}

// Проверяем уже привязанные параметры действия. При изменении тарифа номер берётся из базы.
public sealed class RateAccessFilter(IUnitOfWork store) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (context.ActionArguments.Values.OfType<BaseRateBatch>().SingleOrDefault() is { } batch)
        {
            var ids = batch.ResolveRates().Select(r => r.RoomId).ToArray();
            if (ids is not { Length: > 0 and <= 100 } || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            {
                context.Result = new BadRequestResult();
                return;
            }
            try
            {
                using var response = await CatalogueAccessMiddleware.CheckAsync(http,
                    "http://room-service:8083/internal/units/rate-access", ids);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    context.Result = new StatusCodeResult(response.StatusCode switch
                    {
                        HttpStatusCode.NotFound => 404,
                        HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => 403,
                        _ => 503
                    });
                    return;
                }
                var units = await response.Content.ReadFromJsonAsync<RateUnit[]>(http.RequestAborted);
                if (units == null || units.Any(u => u == null) || !ids.Order().SequenceEqual(units.Select(u => u.Id).Order()))
                {
                    context.Result = new StatusCodeResult(503);
                    return;
                }
                batch.VerifiedRooms = units;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                context.Result = new StatusCodeResult(503);
                return;
            }
        }
        else if (http.Items.ContainsKey(CatalogueAccessMiddleware.Manager))
        {
            long roomId;
            if (context.ActionArguments.TryGetValue("id", out var value) && value is long id)
            {
                var price = await store.RoomPrices.GetByIdAsync(id, http.RequestAborted);
                if (price is not { IsActive: true }) { context.Result = new NotFoundResult(); return; }
                if (context.ActionArguments.Values.OfType<UpdateRoomPriceRequest>().Any(r => !r.IsActive))
                {
                    context.Result = new StatusCodeResult(403);
                    return;
                }
                roomId = price.RoomId;
            }
            else if (context.ActionArguments.Values.OfType<CreateRoomPriceRequest>().SingleOrDefault() is { } request)
                roomId = request.RoomId;
            else { context.Result = new StatusCodeResult(403); return; }

            try
            {
                using var response = await CatalogueAccessMiddleware.CheckAsync(http,
                    $"http://room-service:8083/internal/units/{roomId}/rate-access");
                if (response.StatusCode != HttpStatusCode.NoContent)
                {
                    context.Result = new StatusCodeResult(response.StatusCode switch
                    {
                        HttpStatusCode.NotFound => 404,
                        HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => 403,
                        _ => 503
                    });
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                context.Result = new StatusCodeResult(503);
                return;
            }
        }
        await next();
    }
}
