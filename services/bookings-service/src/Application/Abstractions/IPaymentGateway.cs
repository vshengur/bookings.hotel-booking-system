using BookingService.Application.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Application.Abstractions;

public interface IGuestSpending
{
    Task<IReadOnlyList<ExportPayment>?> GetPaymentsAsync(Guid[] bookingIds, CancellationToken ct);
    Task<IReadOnlyList<CurrencyTotal>?> GetSpentAsync(Guid[] bookingIds, CancellationToken ct);
}

public interface IPaymentGateway
{
    Task CreateIntentAsync(Guid bookingId, decimal amount, CancellationToken ct);
    Task RefundAsync(Guid bookingId, CancellationToken ct);
}
