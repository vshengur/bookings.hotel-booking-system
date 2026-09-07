# room-service

Proper `internal/` package layout (handlers/repository/services/models under
`internal/`, not importable from other modules) — this is the Go layering convention to
copy for other Go services, not auth-service's flat one. `.go-arch-lint.yml` enforces
`handlers → services → repository → models` here and currently passes clean — keep it that
way; don't add a direct `handlers → repository` shortcut even though Go wouldn't stop you.

**Zero tests exist.** `tests/unit/pricing_strategy_test.go` and `room_builder_test.go` used
to be here but tested functions (`NewBasePricingStrategy`, `NewRoomBuilder`, etc.) removed
in an earlier refactor ("Remove pricing logic from Room Service") — the tests were never
deleted alongside the code they tested, so `go test ./...` had been failing to even build
silently until this was cleaned up. Same caveat as auth-service/pricing-service: the first
test added here also sets up the pattern.

**This service didn't build from a clean checkout until recently.**
`cmd/server/main.go` had a vestigial gRPC server (`grpcRoomServer`, every method a
`return nil, nil` stub) importing a generated `proto` package that was gitignored and
never committed — so `go build ./...` failed on a fresh clone. Removed entirely; the
service is REST-only in practice (see `contracts/openapi/room-service.yaml` and
`README.md`'s gRPC section). If you're tempted to re-add gRPC here, generate and commit
the code this time, and update the CLAUDE.md/README/openapi docs together.

## Where things live
- Migrations: versioned SQL files under `migrations/` (`001_...` through `008_...`), not
  GORM auto-migrate. This is the pattern to follow — see auth-service's CLAUDE.md for the
  contrast.
- `RoomID` is `int64` everywhere (DB, DTOs, HTTP path param) — this used to be documented
  as mismatched against bookings-service's `Guid`; it was fixed on the bookings-service
  side (`NormalizeRoomIdType` migration) and this side never needed to change. Don't
  "fix" this again.
- Reservation flow (`ReserveRoom`/`ReleaseRoom` in `internal/handlers/room_handler.go`)
  takes a `booking_reference` string (bookings-service sends the booking GUID as string,
  not a foreign key) — there's no referential integrity between the two services' IDs at
  the DB level, only at the application-call level. Keep that in mind if you're chasing a
  data-consistency bug across the boundary.
- Availability response omits price on purpose (see the comment in
  `internal/models/dto.go`) — pricing is meant to come from pricing-service, which isn't
  wired into this flow yet.

## Contracts
- `contracts/openapi/room-service.yaml` documents only the 3 endpoints bookings-service
  calls, not the full REST surface (search/CRUD also exist but have no known external
  consumer). Extend that file, don't let it silently drift, if you add a new cross-service
  consumer of any other endpoint here.
