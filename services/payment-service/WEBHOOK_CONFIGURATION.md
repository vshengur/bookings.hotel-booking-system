# Payment webhook configuration and remaining work

The current PoC endpoint expects `X-Signature` containing a hex-encoded HMAC-SHA256 calculated over the exact HTTP request bytes. Configure the secret through `Psp__WebhookSecret`; an empty secret returns HTTP 503 and missing/invalid signatures return 401. Only `succeeded` and `failed` statuses, a nonempty GUID booking ID and a provider eventId are accepted. The endpoint supports a top-level `bookingId` or `metadata.bookingId`.

This format must be verified against the actual payment provider before enabling it. The repository does not identify a production provider's signature specification. Do not store the secret in configuration committed to the repository.

The event record is stored before acknowledging the request, keyed by `eventId`. Identical retries are accepted, while reusing an ID with different data returns 409. A background outbox publishes saved events and retries after broker failures. Delivery is at least once: a crash between publish and marking the event as sent, or multiple replicas, can produce duplicate messages with the same MessageId; consumers must tolerate duplicates. Apply the `AddWebhookEvents` EF migration before using this endpoint. Provider timestamp verification remains dependent on the provider's protocol.

`Payment__EnablePspSimulation` defaults to false; when explicitly enabled the service may create a simulated intent after a provider failure. It should only be enabled in a controlled PoC environment.
