# Command validation and booking transitions

All MediatR booking commands implement `IBookingCommand`. `ValidationBehavior` rejects an empty booking ID, validates cancellation reasons and status values, and runs registered `IRequestValidator<T>` instances before the handler. Validators check input only and must not query a repository or call external services. New command types must implement the interface and add an input validator for additional fields.

Creation uses application-owned `CreateBookingItem` values. The validator checks the guest, dates, room values, prices and that nights match the date interval. `Booking` independently protects its own invariants, including dates, positive prices and currency. The domain rechecks transitions when directly invoked; the application also checks them before making an inventory call.

InputValidationException maps to HTTP 400; BookingNotFoundException to 404; BusinessRuleException and optimistic concurrency conflicts to 409; unclassified exceptions map to 500. Do not use InvalidOperationException to indicate absence. External availability, payment and PMS outcomes are handled by their owning service and the orchestration; preliminary validation cannot replace an atomic reservation.

Transitions: Created → AwaitingPayment; AwaitingPayment → Reserved, Expired or Failed; Created/Reserved may also move to Failed on initialization or processing failure; Reserved → Confirmed; Created, AwaitingPayment, Reserved and Confirmed may be cancelled. Cancelled, Failed and Expired cannot move to another status. Repeating the same internal status transition is idempotent; a second public cancellation remains a conflict, while repeated confirmation is accepted. Inventory operations are retried idempotently for terminal status retries.

Tests must exercise pipeline validation through `ISender`, domain methods directly, HTTP error mapping, and saga retries and compensation. Commands sent directly to handler instances bypass MediatR validation and should be limited to focused handler unit tests.
