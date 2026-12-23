export interface Room {
  id: number;
  hotel_id: number;
  hotel: Hotel;
  room_number: string;
  accommodation_type: AccommodationType;
  room_type: string;
  floor: number;
  capacity: number;
  bed_type: string;
  size: number;
  description: string;
  is_active: boolean;
  amenities: Amenity[];
  images: RoomImage[];
}

export type AccommodationType = 'room' | 'villa' | 'entire_accommodation';
export type PropertyType = 'hotel' | 'hostel' | 'aparthotel' | 'resort' | 'guesthouse' | 'villa' | 'holiday_home' | 'cabin';

export const PROPERTY_TYPE_LABEL: Record<PropertyType, string> = {
  hotel: 'Hotel', hostel: 'Hostel', aparthotel: 'Aparthotel', resort: 'Resort',
  guesthouse: 'Guesthouse', villa: 'Villa property', holiday_home: 'Holiday home', cabin: 'Cabins',
};

export interface Hotel {
  id: number;
  name: string;
  property_type: PropertyType;
  city: string;
  country: string;
  address: string;
  images: HotelImage[];
}

export interface HotelImage {
  id: number;
  url: string;
  title: string;
  is_primary: boolean;
}

export const ACCOMMODATION_TYPE_LABEL: Record<AccommodationType, string> = {
  room: 'Room',
  villa: 'Villa',
  entire_accommodation: 'Entire accommodation',
};

export interface Amenity {
  icon_url?: string;
  amenity_type: string;
  name: string;
  description: string;
}

export interface RoomImage {
  description?: string;
  url: string;
  title: string;
  is_primary: boolean;
}

export interface SearchRoomsResponse {
  rooms: Room[];
  total_count: number;
  page: number;
  page_size: number;
  total_pages: number;
}

export interface AvailabilityResponse {
  room_id: number;
  is_available: boolean;
  check_in: string;
  check_out: string;
}

export type BookingStatus =
  | 'Created'
  | 'Pending'
  | 'AwaitingPayment'
  | 'Reserved'
  | 'Confirmed'
  | 'Cancelled'
  | 'Failed'
  | 'Expired';

export type GuestContact = 'found' | 'missing' | 'invalid' | 'unavailable' | 'disabled';

export interface Booking {
  guestContact?: GuestContact;
  id: string;
  guestId: string;
  checkIn: string;
  checkOut: string;
  status: BookingStatus;
  totalPrice: string;
  roomId: number;
  createdAt: string;           // ISO 8601 UTC
  paymentExpiresAt?: string;   // ISO 8601 UTC — null when booking is not awaiting payment
}

export interface PaymentIntentResponse {
  bookingId: string;
  guestContact?: GuestContact;
  intentId: string;
  amount: number; // minor units
  currency: string;
  status: string;
}

export interface SearchParams {
  hotelQuery: string;
  propertyType: PropertyType | '';
  checkIn: string;
  checkOut: string;
  adults: number;
  children: number;
}

export interface RoomPrice {
  periods: { start: string; end: string; amount: number }[];
  roomId: number;
  basePrice: number;
  currency: string;
}
