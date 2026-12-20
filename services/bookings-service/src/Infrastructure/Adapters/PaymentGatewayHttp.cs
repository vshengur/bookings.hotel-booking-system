using BookingService.Application.Abstractions;
using BookingService.Application.Interfaces;
using BookingService.Application.DTOs;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Infrastructure.Adapters;

public class PaymentGatewayHttp : IPaymentGateway, IGuestSpending
{
    private readonly HttpClient _http;
    private readonly IBookingRepository _repo;
    private readonly ILogger<PaymentGatewayHttp> _logger;

    public PaymentGatewayHttp(
        HttpClient http,
        IBookingRepository repo,
        ILogger<PaymentGatewayHttp> logger)
    {
        _http = http;
        _repo = repo;
        _logger = logger;
    }

    public async Task<IReadOnlyList<CurrencyTotal>?> GetSpentAsync(Guid[] bookingIds, CancellationToken ct)
    {
        var totals = await ReadBatchesAsync<CurrencyTotal>("/internal/payments/totals", bookingIds, ct);
        return totals?.GroupBy(t => t.Currency).OrderBy(g => g.Key)
            .Select(g => new CurrencyTotal(g.Key, g.Sum(t => t.Amount))).ToArray();
    }

    public async Task<IReadOnlyList<ExportPayment>?> GetPaymentsAsync(Guid[] bookingIds, CancellationToken ct)
    {
        var payments = await ReadBatchesAsync<ExportPayment>("/internal/payments/export", bookingIds, ct);
        var owned = bookingIds.ToHashSet();
        return payments != null && payments.All(p => p != null && owned.Remove(p.BookingId)) ? payments : null;
    }

    private async Task<List<T>?> ReadBatchesAsync<T>(string path, Guid[] bookingIds, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var result = new List<T>();
            foreach (var batch in bookingIds.Chunk(500))
            {
                using var response = await _http.PostAsJsonAsync(path, batch, deadline.Token);
                response.EnsureSuccessStatusCode();
                var values = await response.Content.ReadFromJsonAsync<T[]>(cancellationToken: deadline.Token);
                if (values == null) return null;
                result.AddRange(values);
            }
            return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            _logger.LogWarning("Payment data unavailable ({Failure})", ex.GetType().Name);
            return null;
        }
    }

    public async Task CreateIntentAsync(Guid bookingId, decimal amount, CancellationToken ct)
    {
        var booking = await _repo.GetAsync(bookingId, ct)
            ?? throw new BookingNotFoundException(bookingId);

        var totalAmount = booking.TotalPrice.Amount;
        var currency = booking.TotalPrice.Currency;

        _logger.LogInformation(
            "Creating payment intent for booking {BookingId} amount {Amount} {Currency}",
            bookingId, totalAmount, currency);

        var body = new CreateIntentBody(bookingId, (long)(totalAmount * 100), currency);
        using var response = await _http.PostAsJsonAsync("/payment/intent", body, ct);

        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"Payment intent creation failed ({(int)response.StatusCode}): {err}",
                null, response.StatusCode);
        }

        _logger.LogInformation("Payment intent created for booking {BookingId}", bookingId);
    }

    public async Task RefundAsync(Guid bookingId, CancellationToken ct)
    {
        _logger.LogInformation("Processing refund for booking {BookingId}", bookingId);
        using var response = await _http.PostAsJsonAsync($"/payment/refund/{bookingId}", new { }, ct);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("Refund failed for booking {BookingId}: {Error}", bookingId, err);
            throw new HttpRequestException($"Refund failed for booking {bookingId}: {err}", null, response.StatusCode);
        }
    }

    private sealed record CreateIntentBody(
        [property: JsonPropertyName("bookingId")] Guid BookingId,
        [property: JsonPropertyName("amount")]    long Amount,
        [property: JsonPropertyName("currency")]  string Currency);
}
