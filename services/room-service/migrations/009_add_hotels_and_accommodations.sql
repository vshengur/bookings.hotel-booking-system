-- A property owns accommodations. A number is therefore only unique within a hotel.
CREATE TABLE IF NOT EXISTS hotels (
    id BIGSERIAL PRIMARY KEY,
    name VARCHAR(200) NOT NULL,
    city VARCHAR(100) NOT NULL,
    country VARCHAR(100) NOT NULL DEFAULT 'Russia',
    address VARCHAR(300),
    created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
);

ALTER TABLE hotels ADD COLUMN IF NOT EXISTS country VARCHAR(100) NOT NULL DEFAULT 'Russia';

INSERT INTO hotels (name, city, country, address)
SELECT 'Grand Central Hotel', 'Moscow', 'Russia', 'Tverskaya Street 10'
WHERE NOT EXISTS (SELECT 1 FROM hotels WHERE name = 'Grand Central Hotel');
INSERT INTO hotels (name, city, country, address)
SELECT 'Riverside Residences', 'Saint Petersburg', 'Russia', 'Embankment 24'
WHERE NOT EXISTS (SELECT 1 FROM hotels WHERE name = 'Riverside Residences');
INSERT INTO hotels (name, city, country, address)
SELECT 'Casa Marina Barcelona', 'Barcelona', 'Spain', 'Passeig de Colom 18'
WHERE NOT EXISTS (SELECT 1 FROM hotels WHERE name = 'Casa Marina Barcelona');
INSERT INTO hotels (name, city, country, address)
SELECT 'Palm Horizon Resort', 'Dubai', 'United Arab Emirates', 'Palm Jumeirah Crescent'
WHERE NOT EXISTS (SELECT 1 FROM hotels WHERE name = 'Palm Horizon Resort');
INSERT INTO hotels (name, city, country, address)
SELECT 'Ubud Canopy Villas', 'Ubud', 'Indonesia', 'Jalan Raya Campuhan 7'
WHERE NOT EXISTS (SELECT 1 FROM hotels WHERE name = 'Ubud Canopy Villas');
INSERT INTO hotels (name, city, country, address)
SELECT 'Maison Lumiere', 'Paris', 'France', 'Rue Saint-Honore 42'
WHERE NOT EXISTS (SELECT 1 FROM hotels WHERE name = 'Maison Lumiere');

ALTER TABLE rooms ADD COLUMN IF NOT EXISTS hotel_id BIGINT;
ALTER TABLE rooms ADD COLUMN IF NOT EXISTS accommodation_type VARCHAR(50) NOT NULL DEFAULT 'room';
UPDATE rooms SET hotel_id = (SELECT id FROM hotels WHERE name = 'Grand Central Hotel') WHERE hotel_id IS NULL;
ALTER TABLE rooms ALTER COLUMN hotel_id SET NOT NULL;
ALTER TABLE rooms ADD CONSTRAINT fk_rooms_hotel FOREIGN KEY (hotel_id) REFERENCES hotels(id);

-- Existing sample stock becomes a meaningful multi-property catalogue.
UPDATE rooms SET hotel_id = (SELECT id FROM hotels WHERE name = 'Riverside Residences'), accommodation_type = 'entire_accommodation' WHERE id IN (8, 9, 10);
UPDATE rooms SET hotel_id = (SELECT id FROM hotels WHERE name = 'Riverside Residences'), accommodation_type = 'villa' WHERE id = 7;

ALTER TABLE rooms DROP CONSTRAINT IF EXISTS rooms_room_number_key;
CREATE UNIQUE INDEX IF NOT EXISTS idx_rooms_hotel_number ON rooms(hotel_id, room_number);
CREATE INDEX IF NOT EXISTS idx_rooms_hotel_accommodation_type ON rooms(hotel_id, accommodation_type);

-- Additional international inventory. Numbers repeat across properties by design.
INSERT INTO rooms (hotel_id, room_number, accommodation_type, room_type, floor, capacity, bed_type, size, description, is_active)
SELECT h.id, v.room_number, v.accommodation_type, v.room_type, v.floor, v.capacity, v.bed_type, v.size, v.description, true
FROM hotels h
JOIN (VALUES
  ('Casa Marina Barcelona', '101', 'room', 'sea-view double', 1, 2, 'Queen Bed', 28.00, 'Bright room overlooking Barcelona marina.'),
  ('Casa Marina Barcelona', '201', 'entire_accommodation', 'family apartment', 2, 4, '2 Queen Beds', 62.00, 'Two-bedroom apartment with a private terrace.'),
  ('Casa Marina Barcelona', '301', 'villa', 'rooftop villa', 3, 5, 'King Beds', 95.00, 'Private rooftop villa with marina views.'),
  ('Palm Horizon Resort', '101', 'room', 'desert king', 1, 2, 'King Bed', 35.00, 'Contemporary king room with a desert skyline view.'),
  ('Palm Horizon Resort', '501', 'entire_accommodation', 'beach apartment', 5, 4, 'King Bed + Sofa Bed', 75.00, 'Beachfront apartment with direct pool access.'),
  ('Palm Horizon Resort', 'V01', 'villa', 'palm villa', 1, 6, '3 King Beds', 140.00, 'Detached villa with private pool on Palm Jumeirah.'),
  ('Ubud Canopy Villas', 'A01', 'villa', 'jungle villa', 1, 2, 'King Bed', 58.00, 'Private villa surrounded by tropical forest.'),
  ('Ubud Canopy Villas', 'A02', 'villa', 'pool villa', 1, 3, 'King Bed + Daybed', 72.00, 'Garden villa with a private infinity pool.'),
  ('Ubud Canopy Villas', 'B01', 'entire_accommodation', 'rice-field house', 1, 5, '2 King Beds', 110.00, 'Entire house with panoramic rice-terrace views.'),
  ('Maison Lumiere', '101', 'room', 'classic double', 1, 2, 'Queen Bed', 24.00, 'Classic Parisian room near the Tuileries.'),
  ('Maison Lumiere', '401', 'room', 'junior suite', 4, 3, 'King Bed + Sofa Bed', 44.00, 'Quiet suite with a view over the city roofs.'),
  ('Maison Lumiere', 'PH1', 'entire_accommodation', 'penthouse apartment', 6, 4, '2 King Beds', 98.00, 'Entire top-floor apartment with an Eiffel Tower view.')
) AS v(hotel_name, room_number, accommodation_type, room_type, floor, capacity, bed_type, size, description)
ON h.name = v.hotel_name
WHERE NOT EXISTS (SELECT 1 FROM rooms r WHERE r.hotel_id = h.id AND r.room_number = v.room_number);
