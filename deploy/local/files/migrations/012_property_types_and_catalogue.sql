ALTER TABLE hotels ADD COLUMN IF NOT EXISTS property_type VARCHAR(50) NOT NULL DEFAULT 'hotel';
ALTER TABLE hotels ADD CONSTRAINT hotels_property_type_check CHECK (property_type IN ('hotel','hostel','aparthotel','resort','guesthouse','villa','holiday_home','cabin'));

UPDATE hotels SET property_type = CASE
  WHEN name LIKE '%Entire accommodation' THEN 'holiday_home'
  WHEN name = 'Riverside Residences' THEN 'aparthotel'
  WHEN name = 'Palm Horizon Resort' THEN 'resort'
  WHEN name = 'Ubud Canopy Villas' THEN 'villa'
  ELSE 'hotel' END
WHERE name IN ('Grand Central Hotel', 'Riverside Residences', 'Casa Marina Barcelona', 'Palm Horizon Resort', 'Ubud Canopy Villas', 'Maison Lumiere') OR name IN ('Riverside Residences — Entire accommodation', 'Casa Marina Barcelona — Entire accommodation', 'Palm Horizon Resort — Entire accommodation', 'Ubud Canopy Villas — Entire accommodation', 'Maison Lumiere — Entire accommodation');

INSERT INTO hotels (name, city, country, address, property_type)
SELECT v.name, v.city, v.country, v.address, v.kind FROM (VALUES
 ('Canal House Hostel', 'Amsterdam', 'Netherlands', 'Prinsengracht 21', 'hostel'),
 ('Alpine Trails Hostel', 'Innsbruck', 'Austria', 'Museumstrasse 8', 'hostel'),
 ('Trastevere Guesthouse', 'Rome', 'Italy', 'Via della Lungaretta 12', 'guesthouse'),
 ('Lisbon Riverside Aparthotel', 'Lisbon', 'Portugal', 'Rua da Prata 35', 'aparthotel'),
 ('Kyoto Garden Ryokan', 'Kyoto', 'Japan', 'Higashiyama 15', 'guesthouse'),
 ('Nordic Pine Cabins', 'Rovaniemi', 'Finland', 'Forest Road 7', 'cabin'),
 ('Aegean Blue Resort', 'Crete', 'Greece', 'Coastal Road 18', 'resort'),
 ('Lakeview Holiday Homes', 'Lucerne', 'Switzerland', 'Seestrasse 9', 'holiday_home'),
 ('Old Town Boutique Hotel', 'Prague', 'Czech Republic', 'Dlouha 11', 'hotel'),
 ('Moscow Central Hostel', 'Moscow', 'Russia', 'Arbat Street 14', 'hostel')
) AS v(name, city, country, address, kind)
WHERE NOT EXISTS (SELECT 1 FROM hotels h WHERE h.name = v.name);

-- Dormitories are booked as a whole private room, not as independently available beds.
INSERT INTO rooms (hotel_id, room_number, accommodation_type, room_type, floor, capacity, bed_type, size, description, is_active)
SELECT h.id, v.number, v.kind, v.room_type, v.floor, v.capacity, v.beds, v.size, v.description, true
FROM (VALUES
 ('Canal House Hostel','P01','room','private double',1,2,'Double Bed',18.00,'Private double room with shared bathroom.'),
 ('Canal House Hostel','D04','room','private four-bed dormitory',1,4,'2 Bunk Beds',24.00,'Entire four-bed dormitory reserved for your group.'),
 ('Canal House Hostel','D06','room','private six-bed dormitory',2,6,'3 Bunk Beds',30.00,'Entire six-bed dormitory with lockers for each guest.'),
 ('Alpine Trails Hostel','D04','room','private four-bed dormitory',1,4,'2 Bunk Beds',25.00,'Whole dormitory for a group, with mountain views.'),
 ('Alpine Trails Hostel','P02','room','private twin',2,2,'Twin Beds',18.00,'Private twin room with shared kitchen access.'),
 ('Trastevere Guesthouse','101','room','courtyard double',1,2,'Queen Bed',23.00,'Quiet private room overlooking the courtyard.'),
 ('Trastevere Guesthouse','102','room','family room',1,4,'Queen Bed + Twin Beds',34.00,'Private family room with ensuite bathroom.'),
 ('Lisbon Riverside Aparthotel','201','room','studio',2,2,'Queen Bed',32.00,'Self-contained studio with kitchenette.'),
 ('Lisbon Riverside Aparthotel','301','room','one-bedroom apartment',3,4,'Queen Bed + Sofa Bed',50.00,'Private apartment with living area and kitchen.'),
 ('Kyoto Garden Ryokan','S1','room','tatami room',1,3,'Futons',26.00,'Traditional tatami room with garden views.'),
 ('Kyoto Garden Ryokan','S2','room','garden suite',1,4,'Futons',40.00,'Japanese-style private suite with garden terrace.'),
 ('Nordic Pine Cabins','C01','entire_accommodation','forest cabin',1,4,'Queen Bed + Bunk Beds',48.00,'Entire heated cabin with kitchen and sauna.'),
 ('Nordic Pine Cabins','C02','entire_accommodation','lakeside cabin',1,6,'2 Queen Beds + Sofa Bed',75.00,'Entire lakeside cabin with private terrace.'),
 ('Aegean Blue Resort','101','room','sea-view double',1,2,'King Bed',30.00,'Resort room with sea-view balcony.'),
 ('Aegean Blue Resort','201','room','family suite',2,4,'King Bed + Twin Beds',55.00,'Family suite with separate sleeping area.'),
 ('Aegean Blue Resort','V01','villa','pool villa',1,6,'3 King Beds',120.00,'Private villa within the resort with a pool.'),
 ('Lakeview Holiday Homes','H01','entire_accommodation','lakeside house',1,6,'3 Queen Beds',130.00,'Entire three-bedroom house with lake views.'),
 ('Lakeview Holiday Homes','H02','entire_accommodation','garden cottage',1,4,'2 Queen Beds',80.00,'Entire cottage with private garden and kitchen.'),
 ('Old Town Boutique Hotel','101','room','classic double',1,2,'Queen Bed',25.00,'Classic room in the historic centre.'),
 ('Old Town Boutique Hotel','202','room','deluxe twin',2,2,'Twin Beds',32.00,'Spacious twin room with city views.'),
 ('Old Town Boutique Hotel','301','room','family suite',3,4,'King Bed + Sofa Bed',52.00,'Family suite with separate lounge.'),
 ('Moscow Central Hostel','P01','room','private double',1,2,'Double Bed',18.00,'Private double room close to central Moscow.'),
 ('Moscow Central Hostel','D04','room','private four-bed dormitory',1,4,'2 Bunk Beds',25.00,'Entire dormitory reserved for your group.')
) AS v(hotel_name, number, kind, room_type, floor, capacity, beds, size, description)
JOIN hotels h ON h.name = v.hotel_name
WHERE NOT EXISTS (SELECT 1 FROM rooms r WHERE r.hotel_id = h.id AND r.room_number = v.number);

INSERT INTO hotel_images (hotel_id, url, title, is_primary, sort_order)
SELECT h.id, 'https://images.unsplash.com/photo-1566073771259-6a8506099945', h.name || ' property', true, 0
FROM hotels h WHERE h.name IN ('Canal House Hostel','Alpine Trails Hostel','Trastevere Guesthouse','Lisbon Riverside Aparthotel','Kyoto Garden Ryokan','Nordic Pine Cabins','Aegean Blue Resort','Lakeview Holiday Homes','Old Town Boutique Hotel','Moscow Central Hostel')
AND NOT EXISTS (SELECT 1 FROM hotel_images i WHERE i.hotel_id = h.id);
INSERT INTO room_images (room_id, url, title, is_primary, sort_order)
SELECT r.id, 'https://images.unsplash.com/photo-1611892440504-42a792e24d32', r.room_type || ' interior', true, 0
FROM rooms r JOIN hotels h ON h.id = r.hotel_id WHERE h.name IN ('Canal House Hostel','Alpine Trails Hostel','Trastevere Guesthouse','Lisbon Riverside Aparthotel','Kyoto Garden Ryokan','Nordic Pine Cabins','Aegean Blue Resort','Lakeview Holiday Homes','Old Town Boutique Hotel','Moscow Central Hostel')
AND NOT EXISTS (SELECT 1 FROM room_images i WHERE i.room_id = r.id);
