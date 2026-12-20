-- Separate the demo catalogue's entire accommodations into their own properties.
INSERT INTO hotels (name, city, country, address)
SELECT h.name || ' — Entire accommodation', h.city, h.country, h.address
FROM hotels h
WHERE h.name IN ('Riverside Residences', 'Casa Marina Barcelona', 'Palm Horizon Resort', 'Ubud Canopy Villas', 'Maison Lumiere')
  AND EXISTS (SELECT 1 FROM rooms r WHERE r.hotel_id = h.id AND r.accommodation_type = 'entire_accommodation')
  AND NOT EXISTS (SELECT 1 FROM hotels target WHERE target.name = h.name || ' — Entire accommodation');

UPDATE rooms r SET hotel_id = target.id
FROM hotels source, hotels target
WHERE r.hotel_id = source.id AND r.accommodation_type = 'entire_accommodation'
  AND source.name IN ('Riverside Residences', 'Casa Marina Barcelona', 'Palm Horizon Resort', 'Ubud Canopy Villas', 'Maison Lumiere')
  AND target.name = source.name || ' — Entire accommodation';

-- Refuse to hide other pre-existing conflicts: operators must resolve them explicitly.
DO $$ BEGIN
  IF EXISTS (SELECT 1 FROM rooms GROUP BY hotel_id HAVING bool_or(accommodation_type = 'entire_accommodation') AND bool_or(accommodation_type <> 'entire_accommodation')) THEN
    RAISE EXCEPTION 'Cannot enforce accommodation rule: mixed accommodation types exist';
  END IF;
END $$;

CREATE OR REPLACE FUNCTION enforce_accommodation_exclusivity() RETURNS trigger AS $$
BEGIN
  -- Serialize concurrent writes for the same property.
  PERFORM id FROM hotels WHERE id = NEW.hotel_id FOR UPDATE;
  IF EXISTS (
    SELECT 1 FROM rooms r WHERE r.hotel_id = NEW.hotel_id AND r.id IS DISTINCT FROM NEW.id
      AND (r.accommodation_type = 'entire_accommodation') <> (NEW.accommodation_type = 'entire_accommodation')
  ) THEN
    RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Entire accommodation cannot be combined with rooms or villas in the same property';
  END IF;
  RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS rooms_accommodation_exclusivity ON rooms;
CREATE TRIGGER rooms_accommodation_exclusivity BEFORE INSERT OR UPDATE OF hotel_id, accommodation_type ON rooms
FOR EACH ROW EXECUTE FUNCTION enforce_accommodation_exclusivity();
