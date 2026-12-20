# Validation and error-handling audit

Scope: active booking, payment, pricing, room and auth services, plus gateway and placeholder services. Findings are based on source inspection; no production traffic or deployed configuration was assessed. Priorities express suggested order, not proof of exploitability.

Update 2026-11-15: PoC HMAC verification, strict webhook status parsing, persistent event IDs and a retrying outbox have been added. Provider-specific signature and timestamp semantics still require verification. Room reservation errors, pricing calculation validation and auth repository failures now have more specific handling; see the relevant service tests. Isolated services were exercised with live PostgreSQL, MongoDB and RabbitMQ for confirmation, payment failure, cancellation, duplicate webhook and a manually published timeout message; the actual 15-minute scheduler delay was not measured.

## P0 — payment webhook trust and parsing

`services/payment-service/src/PaymentService.API/Controllers/PaymentController.cs` accepts webhook requests without validating `X-Signature` (explicit TODO), parses fields with `GetProperty`/`Guid.Parse`, and converts every non-success status to `Failed`. Malformed input can result in an unhandled error and unauthenticated or unexpected statuses can publish payment outcomes. Add authenticated provider-specific verification, strict schema/status validation and replay/idempotency handling, with tests for bad signatures and malformed/unknown events. This is an audit finding, not fixed here.

## P1 — payment validation boundary and failures

`PaymentController.CreateIntent` calls FluentValidation only after looking up an existing intent; the service `PaymentIntentService.CreateIntentAsync` can be called without that validation and supplies default zero amount/currency. Preserve the intentional booking-ID-only lookup flow, but make lookup and creation contracts explicit and protect creation at the application boundary. Payment middleware maps every `InvalidOperationException` to 404. The service treats every `DbUpdateException` as a uniqueness conflict, while refund returns `200` even when the provider reports failure. Use specific result/error types and tests for database/provider failures. See `PaymentController.cs`, `PaymentIntentService.cs`, `PaymentService.API/Middleware/ExceptionHandlingMiddleware.cs`.

## P1 — room service error classification

Gin binding tags validate input shape and the service checks date ordering; the repository serializes holds. However, reserve and confirm handlers map every service error (including infrastructure failures) to 409, and availability maps all service errors to 500. Introduce typed invalid-input, conflict, not-found and infrastructure errors, map them to 400/409/404/500, and test both database failure and overlap cases. See `services/room-service/internal/handlers/room_handler.go` and `internal/repository/room_repository.go`.

## P1 — pricing validation and mapping

`PricingService.Application/Services/PricingService.cs` checks dates after querying the repository and uses `InvalidOperationException` for both missing and inactive prices. `PricingService/Middleware/ExceptionHandlingMiddleware.cs` maps all invalid operations to 404 and all database update errors to 400, including raw database details. Validate input before I/O, define distinct not-found/conflict errors and avoid exposing persistence details. Add tests for invalid dates, inactive/missing prices, concurrency and infrastructure failure.

## P1 — authentication input and external calls

`services/auth-service/handlers/user.go` binds directly to persistence models, and the service methods do not provide a common validation boundary. Separate API request DTOs from persisted users and validate them before writes; distinguish not-found and repository failures. `services/auth-service/services/auth_service.go` uses a fixed OAuth state and logs the token; address state verification and remove sensitive logging in a separately scoped security change. Check direct service calls and error paths with tests.

## P2 — gateway and placeholders

The active `services/dev-gateway` is an nginx routing layer; backend services own domain validation. The .NET `services/api-gateway` is parked in the documented PoC topology, so it should not become a second business-rule authority. Inventory and notification service directories are placeholders: there are no active command handlers to audit. Reassess them when implementations are added.

## Booking follow-up

The booking application has command validation, explicit not-found/input errors and domain state checks. Its HTTP creation boundary still returns 409 for state conflicts and 400 for input errors; repeat confirmation succeeds, repeat public cancellation returns 409. Inventory operations are cross-service and cannot be made transactional with the booking database by input validation alone; use integration tests and a durable coordination strategy when hardening failure recovery.
