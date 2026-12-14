CREATE TABLE IF NOT EXISTS hotel_images (
    id BIGSERIAL PRIMARY KEY,
    hotel_id BIGINT NOT NULL REFERENCES hotels(id) ON DELETE CASCADE,
    url VARCHAR(1000) NOT NULL,
    title VARCHAR(200) NOT NULL DEFAULT '',
    is_primary BOOLEAN NOT NULL DEFAULT FALSE,
    sort_order INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS idx_hotel_images_hotel_id ON hotel_images(hotel_id);
CREATE UNIQUE INDEX IF NOT EXISTS idx_hotel_images_primary ON hotel_images(hotel_id) WHERE is_primary;

-- Illustrative property images for the demo catalogue; do not overwrite existing photos.
INSERT INTO hotel_images (hotel_id, url, title, is_primary, sort_order)
SELECT h.id, photo.url, h.name || ' exterior', true, 0
FROM hotels h
JOIN (VALUES
  ('Grand Central Hotel', 'https://images.unsplash.com/photo-1566073771259-6a8506099945'),
  ('Riverside Residences', 'https://images.unsplash.com/photo-1542314831-068cd1dbfeeb'),
  ('Casa Marina Barcelona', 'https://images.unsplash.com/photo-1564501049412-61c2a3083791'),
  ('Palm Horizon Resort', 'https://images.unsplash.com/photo-1540541338287-41700207dee6'),
  ('Ubud Canopy Villas', 'https://images.unsplash.com/photo-1571896349842-33c89424de2d'),
  ('Maison Lumiere', 'https://images.unsplash.com/photo-1551882547-ff40c63fe5fa')
) AS photo(name, url) ON h.name = photo.name OR h.name = photo.name || ' — Entire accommodation'
WHERE NOT EXISTS (SELECT 1 FROM hotel_images existing WHERE existing.hotel_id = h.id);

-- Newer demo rooms do not have pictures yet. Room images remain independent of hotel images.
INSERT INTO room_images (room_id, url, title, is_primary, sort_order)
SELECT r.id, 'https://images.unsplash.com/photo-1611892440504-42a792e24d32', r.room_type || ' interior', true, 0
FROM rooms r
WHERE r.id > 10 AND NOT EXISTS (SELECT 1 FROM room_images img WHERE img.room_id = r.id);
