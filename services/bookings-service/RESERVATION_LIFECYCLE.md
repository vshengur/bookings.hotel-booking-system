# Reservation lifecycle (P0)

- Set `Booking__HoldMinutes` on bookings-service (integer 1–1440, default 15). Each new booking snapshots the duration in `bookings.hold_minutes`. Existing records keep 15 minutes on migration. Restarting with a different value leaves active deadlines unchanged.
- The UTC deadline is creation time plus that duration. Booking exposes it as `paymentExpiresAt`, passes it to Room as `reserved_until` and schedules only the remaining time in Hangfire. Deploy Room before Booking. Legacy callers without a deadline keep Room's 15-minute default.
- Creation acquires real holds before persisting the booking. A conflict returns HTTP 409. A partial acquisition or persistence failure releases the holds for that booking reference.
- Room-service serializes reservations for each room with a PostgreSQL parent-row `FOR UPDATE` lock covering cleanup, overlap detection and insertion. Date intervals are half-open: checkout on another booking's check-in date is allowed. This works across service replicas.
- Repeating reserve with the same booking reference and dates returns the original hold without extending its expiry. A different date range with that reference is rejected.
- Both API confirmation and PMS confirmation pass through `SetBookingStatusCommandHandler`, which calls `POST /api/rooms/{id}/confirm` before saving `Confirmed`. Confirmation clears `reserved_until`; cleanup cannot delete the permanent reservation. Expired/released holds cannot be confirmed.
- Cancellation (including a confirmed booking), payment failure and payment timeout release inventory before saving a terminal status. Release is idempotent and scoped to room + booking reference. Inventory failures propagate so the status transition can be retried.
- Expired holds stop blocking both search and availability immediately, even before the periodic cleanup worker runs. Timestamps are normalized to UTC at PostgreSQL's microsecond precision.
- The saga preserves the booking's `Expired` status on payment timeout, cancels scheduled payment timeouts on cancellation and ignores late messages in its cancelled/failed states.

No schema migration is required. Deploy the updated room-service and bookings-service together (room-service first when rolling out separately).

## Verification

From the repository root:

```powershell
dotnet test services/bookings-service/src/Tests/BookingService.Tests.csproj
dotnet test quality/arch-tests/BookingsService.ArchTests/BookingsService.ArchTests.csproj
```

PostgreSQL tests use a dedicated database configured explicitly by the caller. Each test creates and removes its own schema and loads the production room migrations without seed data. Without this variable, the PostgreSQL tests are skipped.

```powershell
$env:ROOM_TEST_DATABASE_DSN = 'host=127.0.0.1 port=<test-port> user=postgres password=<test-password> dbname=postgres sslmode=disable'
Push-Location services/room-service
try { go test ./... -count=1 } finally { Pop-Location }
```

Coverage includes a race between 20 reservations (exactly one winner), partially overlapping and adjacent dates, idempotent reserve/confirm/release, expiry before cleanup, confirmed reservations surviving cleanup, scoped release, rollback of partial acquisition, HTTP confirmation contract and MassTransit saga paths for confirmation, payment failure, timeout and cancellation.

The existing simulated PMS integration still has no separate PMS response timeout; this change covers the scheduled payment timeout and room hold expiry.
