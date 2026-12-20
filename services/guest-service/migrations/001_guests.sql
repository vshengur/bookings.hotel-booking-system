CREATE TABLE IF NOT EXISTS guests (
    id uuid PRIMARY KEY,
    first_name varchar(200) NOT NULL CHECK (btrim(first_name) <> ''),
    last_name varchar(200) NOT NULL CHECK (btrim(last_name) <> ''),
    email varchar(254) NOT NULL,
    phone varchar(16) NOT NULL DEFAULT '',
    date_of_birth date,
    street varchar(200) NOT NULL DEFAULT '',
    city varchar(100) NOT NULL DEFAULT '',
    country varchar(100) NOT NULL DEFAULT '',
    postal_code varchar(24) NOT NULL DEFAULT '',
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);
