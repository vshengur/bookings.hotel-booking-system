namespace PricingService.Application.Services;
public sealed class PricingConflictException(string message) : Exception(message);
