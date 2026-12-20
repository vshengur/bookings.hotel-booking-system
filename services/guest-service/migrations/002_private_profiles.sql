CREATE TABLE guests (
    id uuid PRIMARY KEY,
    payload bytea NOT NULL CHECK (octet_length(payload) > 28),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);
CREATE TABLE guest_storage (
    version integer PRIMARY KEY CHECK (version = 2),
    key_check bytea NOT NULL
);
