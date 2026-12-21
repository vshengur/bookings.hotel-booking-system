CREATE TABLE IF NOT EXISTS property_managers (
    hotel_id bigint NOT NULL REFERENCES hotels(id) ON DELETE CASCADE,
    manager_id uuid NOT NULL,
    PRIMARY KEY (hotel_id, manager_id)
);
CREATE INDEX IF NOT EXISTS ix_property_managers_subject ON property_managers (manager_id, hotel_id);
