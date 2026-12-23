import type { Amenity, Room } from './types';

export const suggestions: Record<string, string> = {
  WiFi: 'basic', 'Air Conditioning': 'basic', 'Work Desk': 'basic', 'Private Bathroom': 'bathroom',
  TV: 'entertainment', Kitchenette: 'kitchen', 'Full Kitchen': 'kitchen', Terrace: 'view',
  'City View': 'view', 'Garden View': 'view', 'Sea View': 'view', Safe: 'basic',
  'Step-free Access': 'accessibility', 'Roll-in Shower': 'accessibility', 'Washing Machine': 'basic',
};

export const label = (name: string) => name === 'WiFi' ? 'Wi-Fi' : name;

export function amenityFields(data: FormData): Amenity[] {
  return data.getAll('amenity').map(value => JSON.parse(String(value)) as Amenity);
}

export function hasAmenities(room: Room, names: string[]) {
  return names.every(name => room.amenities?.some(item => item.name === name));
}

export function amenityOptions(rooms: Room[], selected: string[]) {
  const counts = new Map<string, number>(selected.map(name => [name, 0]));
  for (const room of rooms) {
    for (const name of new Set(room.amenities?.map(item => item.name))) {
      counts.set(name, (counts.get(name) ?? 0) + 1);
    }
  }
  return Array.from(counts).sort(([a, x], [b, y]) => y - x || a.localeCompare(b));
}
