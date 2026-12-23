import type {
  SearchRoomsResponse,
  Room,
  Hotel,
  RoomPrice,
  PropertyType,
  Booking,
  PaymentIntentResponse,
} from '../types';
import { getToken, getUserInfo } from '../auth';

const BASE = import.meta.env.VITE_GATEWAY_URL ?? 'http://localhost:8080';

function authHeaders(): Record<string, string> {
  const token = getToken();
  return token ? { Authorization: `Bearer ${token}` } : {};
}

export class GatewayError extends Error {
  constructor(readonly status: number, path: string, message: string) {
    super(`${status} ${path}: ${message}`);
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(`${BASE}${path}`, {
    ...init,
    headers: { 'Content-Type': 'application/json', ...authHeaders(), ...init?.headers },
  });
  if (!res.ok) {
    const text = await res.text().catch(() => res.statusText);
    throw new GatewayError(res.status, path, text);
  }
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return text ? JSON.parse(text) as T : undefined as T;
}

export interface GuestDetails {
  preferences?: { roomType: string; floor: string };
  firstName: string;
  lastName: string;
  phone: string;
  dateOfBirth: string | null;
  address: { street: string; city: string; country: string; postalCode: string };
}
export interface GuestProfile extends GuestDetails {
  id: string;
  email: string;
  updatedAt: string;
}

// A storage event from a second tab may still be queued when the form is submitted.
export async function guestProfile(owner: string, method: 'GET' | 'POST' | 'PUT', signal: AbortSignal, details?: GuestDetails) {
  if (getUserInfo()?.sub !== owner) throw new Error('Account changed');
  const result = await request<GuestProfile>(method === 'POST' ? '/api/guests' : '/api/guests/me', {
    method, signal, body: details && JSON.stringify(details),
  });
  if (result.id !== owner || getUserInfo()?.sub !== owner) throw new Error('Account changed');
  return result;
}

export async function deleteAccount(owner: string, confirmation: string) {
  const token = getToken();
  if (!token || confirmation !== 'DELETE' || getUserInfo()?.sub !== owner || token !== getToken()) {
    return 'session';
  }
  const response = await fetch(`${BASE}/api/auth/me`, {
    method: 'DELETE', redirect: 'error', cache: 'no-store', signal: AbortSignal.timeout(22000),
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    body: JSON.stringify({ confirm: confirmation }),
  });
  if (response.status === 204) return 'deleted';
  if (response.status === 202) return 'pending';
  if (response.status === 401) return 'session';
  if (response.status === 409) {
    const { code } = await response.json();
    if (code === 'active_booking' || code === 'unsettled_payment') return code as string;
  }
  return 'unavailable';
}

export interface RoomOrderDecision {
  purpose: 'room-order';
  version: number;
  revision: number;
  granted: boolean;
  changedAt: string | null;
}

export async function roomOrderConsent(owner: string, signal: AbortSignal, change?: { revision: number; granted: boolean }) {
  if (getUserInfo()?.sub !== owner) throw new Error('Account changed');
  const result = await request<RoomOrderDecision>('/api/guests/me/consents/room-order', {
    method: change ? 'PUT' : 'GET', cache: 'no-store', redirect: 'error', signal: AbortSignal.any([signal, AbortSignal.timeout(8000)]),
    body: change && JSON.stringify({ version: 1, revision: change.revision, granted: change.granted }),
  });
  if (getUserInfo()?.sub !== owner || result.purpose !== 'room-order' || result.version !== 1 ||
      !Number.isSafeInteger(result.revision) || result.revision < 0 || typeof result.granted !== 'boolean' ||
      (result.granted && (!result.changedAt || result.revision === 0)) ||
      (change && result.granted !== change.granted)) throw new Error('Could not verify choice');
  return result;
}

interface GuestArchive {
  version: number;
  account: { id: string };
  profile: GuestProfile | null;
  bookings: { id: string }[];
  payments: { bookingId: string }[];
  notifications: { id: string }[];
  emailEnabled: boolean;
  roomOrderConsent: RoomOrderDecision;
  consentHistory: RoomOrderDecision[];
}

export async function guestArchive(owner: string, signal: AbortSignal) {
  if (getUserInfo()?.sub !== owner) throw new Error('Account changed');
  const response = await fetch(`${BASE}/api/guests/me/export`, {
    headers: authHeaders(), signal, cache: 'no-store', redirect: 'error',
  });
  if (!response.ok || !response.headers.get('Content-Type')?.includes('application/json') ||
      !response.headers.get('Cache-Control')?.includes('no-store')) {
    throw new Error('Export unavailable');
  }
  // Keep the original JSON bytes so decimal amounts and long IDs are not rounded.
  const file = await response.blob();
  const data: GuestArchive = JSON.parse(await file.text());
  if (signal.aborted || getUserInfo()?.sub !== owner || data.version !== 1 || data.account.id !== owner ||
      (data.profile !== null && data.profile.id !== owner) || typeof data.emailEnabled !== 'boolean' ||
      !Array.isArray(data.bookings) || !Array.isArray(data.notifications) || !Array.isArray(data.payments) ||
      data.roomOrderConsent?.purpose !== 'room-order' || !Array.isArray(data.consentHistory)) {
    throw new Error('Unexpected export');
  }
  return { file, data };
}

export interface BookingNotice {
  id: string;
  bookingId: string;
  status: 'Confirmed' | 'Cancelled' | 'Expired' | 'Failed';
  checkIn: string;
  checkOut: string;
  createdAt: string;
  readAt: string | null;
}

export const getBookingNotices = () => request<BookingNotice[]>('/api/booking/notifications');
export const markNoticeRead = (id: string) =>
  request<void>(`/api/booking/notifications/${id}/read`, { method: 'POST' });

export async function connectInbox(onChange: () => void, onSync: () => void, signal: AbortSignal) {
  const { HubConnectionBuilder, LogLevel } = await import('@microsoft/signalr');
  if (signal.aborted) return;
  const hub = new HubConnectionBuilder()
    .withUrl(`${BASE}/hubs/booking`, { accessTokenFactory: () => getToken() ?? '' })
    .withAutomaticReconnect({ nextRetryDelayInMilliseconds: c => Math.min(30000, 1000 * 2 ** c.previousRetryCount) })
    .configureLogging(LogLevel.None)
    .build();
  hub.on('BookingInboxChanged', onChange);
  hub.onreconnected(onSync);
  let retry: number | undefined;
  signal.addEventListener('abort', () => {
    window.clearTimeout(retry);
    void hub.stop();
  }, { once: true });
  async function start() {
    if (signal.aborted) return;
    try {
      await hub.start();
      onSync();
    } catch {
      if (!signal.aborted) retry = window.setTimeout(start, 10000);
    }
  }
  await start();
}

export async function checkGuestSession() {
  const { claims } = await request<{ claims: { sub: string; role: string } }>('/api/auth/validate-token');
  if (!claims.sub || claims.role === 'admin') throw new Error('Use a non-admin Google account.');
  const guest = await guestProfile(claims.sub, 'GET', new AbortController().signal);
  if (!guest.firstName || !guest.lastName) throw new Error('Complete the guest profile first.');
  const { HubConnectionBuilder, HttpTransportType, LogLevel } = await import('@microsoft/signalr');
  for (const transport of [HttpTransportType.LongPolling, HttpTransportType.WebSockets]) {
    const hub = new HubConnectionBuilder()
      .withUrl(`${BASE}/hubs/booking`, { transport, accessTokenFactory: () => getToken() ?? '' })
      .configureLogging(LogLevel.None)
      .build();
    try {
      await hub.start();
      if (!hub.connectionId) throw new Error();
    } catch {
      // A browser transport error can include a URL containing the access token.
      throw new Error(`SignalR ${HttpTransportType[transport]} handshake failed`);
    } finally {
      await hub.stop();
    }
  }
  return claims.sub;
}

export const lookupGuest = (id: string) => request<GuestProfile>(`/api/guests/${encodeURIComponent(id)}`);

// ── Rooms ──────────────────────────────────────────────────────────────────

function toRfc3339(date: string): string {
  return date.includes('T') ? date : `${date}T00:00:00Z`;
}

export function searchRooms(
  checkIn: string,
  checkOut: string,
  adults: number,
  children: number,
  hotelId = 0,
  hotelQuery = '',
  page = 1,
  propertyType: PropertyType | '' = '',
): Promise<SearchRoomsResponse> {
  const q = new URLSearchParams({
    checkIn:  toRfc3339(checkIn),
    checkOut: toRfc3339(checkOut),
    adults: String(adults),
    children: String(children),
    page: String(page),
    pageSize: '100',
  });
  if (hotelId > 0) q.set('hotelId', String(hotelId));
  if (hotelQuery.trim()) q.set('hotelQuery', hotelQuery.trim());
  if (propertyType) q.set('propertyType', propertyType);
  return request(`/api/rooms/search?${q}`);
}

export async function searchAllRooms(checkIn: string, checkOut: string, adults: number, children: number, hotelId = 0, hotelQuery = '', propertyType: PropertyType | '' = ''): Promise<Room[]> {
  const first = await searchRooms(checkIn, checkOut, adults, children, hotelId, hotelQuery, 1, propertyType);
  const remaining = await Promise.all(Array.from({ length: Math.max(0, first.total_pages - 1) }, (_, index) =>
    searchRooms(checkIn, checkOut, adults, children, hotelId, hotelQuery, index + 2, propertyType)));
  return [first, ...remaining].flatMap(page => page.rooms ?? []);
}

export function getHotels(): Promise<{ hotels: Hotel[] }> {
  return request('/api/hotels');
}

export interface ManagedRate extends RoomPrice {
  revision: number;
  id: number;
  validFrom: string;
  validTo: string | null;
}
type Versioned<T> = T & { updated_at: string };
export type CatalogueData = { hotels: Versioned<Hotel>[]; rooms: Versioned<Room>[]; rates: ManagedRate[] };
export type Listing = { kind: 'property'; item: Versioned<Hotel> } | { kind: 'unit'; item: Versioned<Room> };
export type GalleryPhoto = { url: string; title: string; description?: string };
type ListingFields = Omit<Hotel, 'id' | 'images'> | Pick<Room,
  'room_number' | 'room_type' | 'floor' | 'capacity' | 'bed_type' | 'size' | 'description' | 'amenities'>;
export type Draft = {
  hotel_id?: number;
  property?: Omit<Hotel, 'id' | 'images'> & { photo: string };
  room: Omit<Room, 'id' | 'hotel' | 'hotel_id' | 'is_active' | 'images'> & {
    images: { url: string; is_primary: boolean }[];
  };
};

export async function catalogue(): Promise<CatalogueData> {
  const [inventory, rates] = await Promise.all([
    request<Pick<CatalogueData, 'hotels' | 'rooms'>>('/api/rooms/catalogue', { cache: 'no-store' }),
    request<ManagedRate[]>('/api/pricing/active', { cache: 'no-store' }),
  ]);
  const ids = new Set(inventory.rooms.map(r => r.id));
  return { ...inventory, rates: rates.filter(r => ids.has(r.roomId)) };
}

function manage<T>(owner: string, path: string, method: string, body?: unknown) {
  const current = getUserInfo();
  if (current?.sub !== owner || (current.role !== 'admin' && current.role !== 'manager')) throw new Error('Session changed');
  return request<T>(path, { method, body: JSON.stringify(body), signal: AbortSignal.timeout(12000) });
}

export function createDraft(owner: string, draft: Draft) {
  return manage<Room>(owner, '/api/rooms/catalogue', 'POST', draft);
}

export type CalendarPeriod = { start: string; end: string } & (
  { status: 'blocked'; block_id: number } | { status: 'held' | 'booked' }
);

export type PropertyStay = {
  id: string; rooms: string[]; arrival: string; departure: string; adults: number; children: number;
  status: string; checkedInAtUtc: string | null; checkedOutAtUtc: string | null; canCheckIn: boolean; canCheckOut: boolean;
};
export type StayPage = {
  stays: PropertyStay[]; total: number;
  payments: { currency: string; gross: number; refunded: number; net: number }[] | null;
};

export async function propertyStays(owner: string, propertyId: number, start: string, end: string, page: number, signal: AbortSignal) {
  if (getUserInfo()?.sub !== owner) throw new Error('Account changed');
  const query = new URLSearchParams({ start, end, page: String(page) });
  const result = await request<StayPage>(`/api/bookings/properties/${propertyId}/stays?${query}`, { signal, cache: 'no-store' });
  if (getUserInfo()?.sub !== owner) throw new Error('Account changed');
  return result;
}

export function registerStay(owner: string, propertyId: number, id: string, operation: 'check-in' | 'check-out') {
  return manage<void>(owner, `/api/bookings/properties/${propertyId}/stays/${id}/${operation}`, 'POST');
}

export async function propertyOccupancy(owner: string, hotelId: number, start: string, end: string, signal: AbortSignal) {
  if (getUserInfo()?.sub !== owner) throw new Error('Account changed');
  const query = new URLSearchParams({ start, end });
  const result = await request<import('../occupancy').OccupancyRow[]>(
    `/api/rooms/catalogue/properties/${hotelId}/occupancy?${query}`, { cache: 'no-store', signal });
  if (getUserInfo()?.sub !== owner) throw new Error('Account changed');
  return result;
}

export function roomCalendar(roomId: number, signal: AbortSignal) {
  return request<CalendarPeriod[]>(`/api/rooms/catalogue/units/${roomId}/calendar`, { cache: 'no-store', signal });
}

export function closeDates(owner: string, roomId: number, start: string, end: string) {
  return manage<void>(owner, `/api/rooms/catalogue/units/${roomId}/blocks`, 'POST', { start, end });
}

export function reopenDates(owner: string, roomId: number, blockId: number) {
  return manage<void>(owner, `/api/rooms/catalogue/units/${roomId}/blocks/${blockId}`, 'DELETE');
}

export function saveListing(owner: string, listing: Listing, fields: ListingFields, photos: GalleryPhoto[]) {
  const path = listing.kind === 'property' ? 'properties' : 'units';
  return manage<void>(owner, `/api/rooms/catalogue/${path}/${listing.item.id}`, 'PUT',
    { ...fields, updated_at: listing.item.updated_at, photos });
}

export function saveRate(owner: string, room: Room, basePrice: number, rate?: ManagedRate) {
  return rate
    ? manage<ManagedRate>(owner, `/api/pricing/room-price/${rate.id}`, 'PUT',
        { basePrice, validFrom: rate.validFrom, validTo: rate.validTo, isActive: true })
    : manage<ManagedRate>(owner, '/api/pricing/room-price', 'POST',
        { roomId: room.id, roomType: room.room_type, basePrice, currency: 'EUR', validFrom: new Date().toISOString() });
}

export function publishDraft(owner: string, roomId: number) {
  return manage<void>(owner, `/api/rooms/${roomId}/publish`, 'POST');
}

export function getActiveRoomPrices(): Promise<RoomPrice[]> {
  return request('/api/pricing/active', { cache: 'no-store' });
}

export function changeCalendarRate(owner: string, rate: ManagedRate, start: string, end: string, amount: number | null) {
  return manage<ManagedRate>(owner, `/api/pricing/room-price/${rate.id}/calendar`, 'PUT',
    { start, end, amount, revision: rate.revision });
}

export function getRoom(id: number): Promise<Room> {
  return request(`/api/rooms/${id}`);
}

export function checkRoomAvailability(
  id: number,
  checkIn: string,
  checkOut: string,
): Promise<{ is_available: boolean }> {
  const q = new URLSearchParams({ checkIn: toRfc3339(checkIn), checkOut: toRfc3339(checkOut) });
  return request(`/api/rooms/${id}/availability?${q}`);
}

// ── Bookings ───────────────────────────────────────────────────────────────

export interface CreateBookingPayload {
  bookingId: string;
  guestId: string;
  checkIn: string;   // "YYYY-MM-DD"
  checkOut: string;  // "YYYY-MM-DD"
  items: {
    roomId: number;
    adults: number;
    children: number;
    nights: number;
    pricePerNight: { amount: number; currency: string };
    nightlyAmounts: number[];
  }[];
  promoCode?: string;
}

export function createBooking(payload: CreateBookingPayload): Promise<{ bookingId: string }> {
  return request('/api/booking', { method: 'POST', body: JSON.stringify(payload) });
}

export function getBooking(id: string, includeContact = false): Promise<Booking> {
  return request(`/api/booking/${id}${includeContact ? '?includeContact=true' : ''}`);
}

export function cancelBooking(id: string, reason?: string): Promise<void> {
  return request(`/api/booking/${id}/cancel`, {
    method: 'POST',
    body: JSON.stringify({ reason: reason ?? 'Cancelled by user' }),
  });
}

export interface CurrencyTotal { currency: string; amount: number }

export interface BookingHistory {
  bookings: Booking[];
  summary: {
    totalBookings: number;
    confirmedBookings: number;
    pastStays: number;
    confirmedTotals: CurrencyTotal[];
    totalSpent: CurrencyTotal[] | null;
  };
  page: number;
  pageSize: number;
}

export function getBookingHistory(guestId: string, page = 1): Promise<BookingHistory> {
  const q = new URLSearchParams({ guestId, page: String(page), pageSize: '20' });
  return request(`/api/bookings/history?${q}`);
}

export function getMyBookings(guestId: string, page = 1): Promise<Booking[]> {
  const q = new URLSearchParams({ guestId, page: String(page), pageSize: '20' });
  return request(`/api/bookings?${q}`);
}

// ── Payment ────────────────────────────────────────────────────────────────

export function createPaymentIntent(bookingId: string, includeContact = false): Promise<PaymentIntentResponse> {
  return request(includeContact ? '/payment/intent?includeContact=true' : '/payment/intent', {
    method: 'POST',
    body: JSON.stringify({ bookingId }),
  });
}

// The backend exposes this endpoint only in explicitly enabled Development mode.
export type TestPaymentScenario = 'success' | 'insufficient_funds' | 'expired_card' | 'bank_unavailable';

export function simulatePaymentSuccess(bookingId: string, scenario: TestPaymentScenario = 'success'): Promise<void> {
  return request(`/payment/simulate/${bookingId}?scenario=${encodeURIComponent(scenario)}`, {
    method: 'POST',
  });
}

export type Manager = { id: string; name: string; email: string };
const managerPath = (id: number) => `/api/rooms/catalogue/properties/${id}/managers`;

export async function propertyAccess(id: number, signal: AbortSignal) {
  const [managers, assigned] = await Promise.all([
    request<Manager[]>('/api/auth/managers', { cache: 'no-store', signal }),
    request<string[]>(managerPath(id), { cache: 'no-store', signal }),
  ]);
  return { managers, assigned };
}

export function assignManager(owner: string, id: number, manager: string, grant: boolean) {
  if (getUserInfo()?.role !== 'admin') throw new Error('Session changed');
  return manage<void>(owner, managerPath(id) + '/' + encodeURIComponent(manager), grant ? 'PUT' : 'DELETE');
}

export type RoleAccount = Manager & { role: 'guest' | 'manager'; version: string };

export function roleAccounts(signal: AbortSignal) {
  return request<RoleAccount[]>('/api/auth/property-roles', { cache: 'no-store', signal });
}

export function assignedProperties(subject: string, signal: AbortSignal) {
  return request<number[]>(`/api/rooms/catalogue/managers/${encodeURIComponent(subject)}/properties`, { cache: 'no-store', signal });
}

export function changePropertyRole(owner: string, account: RoleAccount, role: RoleAccount['role']) {
  if (getUserInfo()?.role !== 'admin') throw new Error('Session changed');
  return manage<void>(owner, '/api/auth/property-roles/' + encodeURIComponent(account.id), 'PUT', { role, version: account.version });
}

export function importMissingRates(owner: string, rates: import('../rateSheet').RateRow[]) {
  return manage<void>(owner, '/api/pricing/room-price/batch', 'POST', { rates });
}

export function createMissingRates(owner: string, roomIds: number[], basePrice: number) {
  return manage<void>(owner, '/api/pricing/room-price/batch', 'POST', { roomIds, basePrice });
}
