import { useNightlyRate } from '../useNightlyRate';
import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { getHotels, getMyBookings, searchAllRooms } from '../api/gateway';
import { useSearch } from '../useSearch';
import { getGuestId, isAuthenticated } from '../auth';
import { ACCOMMODATION_TYPE_LABEL, PROPERTY_TYPE_LABEL, type PropertyType, type Booking, type BookingStatus, type Hotel, type Room } from '../types';

const today = () => new Date().toISOString().slice(0, 10);
const ACTIVE_STATUSES = new Set<BookingStatus>(['Created', 'Pending', 'AwaitingPayment', 'Reserved', 'Confirmed']);
const RESULTS_KEY = 'hotel_search_results';
const HOTELS_PER_PAGE = 5;

interface SavedResults {
  rooms: Room[];
  conflicts: Booking[];
  searched: boolean;
  expandedHotels: number[];
  page?: number;
}

function readResults(): SavedResults {
  try {
    const saved = sessionStorage.getItem(RESULTS_KEY);
    if (saved) return JSON.parse(saved) as SavedResults;
  } catch { /* Ignore invalid or unavailable storage. */ }
  return { rooms: [], conflicts: [], searched: false, expandedHotels: [] };
}

function datesOverlap(aIn: string, aOut: string, bIn: string, bOut: string): boolean { return aIn < bOut && aOut > bIn; }
function groupByHotel(rooms: Room[]): Room[][] {
  return Array.from(rooms.reduce((groups, room) => {
    const key = room.hotel?.id ?? room.hotel_id ?? 0;
    groups.set(key, [...(groups.get(key) ?? []), room]);
    return groups;
  }, new Map<number, Room[]>()).values());
}
export default function SearchPage() {
  const pricing = useNightlyRate();
  function formatPrice(room: Room) {
    if (pricing.error) return 'Price unavailable';
    if (!pricing.ready) return 'Loading price…';
    const { amount, currency, simulated } = pricing.rate(room);
    return `${amount} ${currency} / night${simulated ? ' (test rate)' : ''}`;
  }
  const { params, setParams } = useSearch();
  const [savedResults] = useState(readResults);
  const [rooms, setRooms] = useState<Room[]>(savedResults.rooms);
  const [hotels, setHotels] = useState<Hotel[]>([]);
  const [conflictBookings, setConflictBookings] = useState<Booking[]>(savedResults.conflicts);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [searched, setSearched] = useState(savedResults.searched);
  const [expandedHotels, setExpandedHotels] = useState<number[]>(savedResults.expandedHotels ?? []);
  const [page, setPage] = useState(savedResults.page ?? 1);
  const [suggestionsOpen, setSuggestionsOpen] = useState(false);
  const [activeSuggestion, setActiveSuggestion] = useState(-1);

  useEffect(() => {
    void getHotels().then(response => setHotels(response.hotels ?? [])).catch(() => setError('Hotel catalogue is unavailable. Please try again later.'));
  }, []);

  useEffect(() => {
    try {
      sessionStorage.setItem(RESULTS_KEY, JSON.stringify({ rooms, conflicts: conflictBookings, searched, expandedHotels, page }));
    } catch { /* Search remains usable without browser storage. */ }
  }, [rooms, conflictBookings, searched, expandedHotels, page]);

  async function handleSearch(e: React.FormEvent) {
    e.preventDefault(); setError(''); setConflictBookings([]); setRooms([]); setSearched(false); setExpandedHotels([]); setPage(1); setLoading(true);
    try {
      const [result, myBookings] = await Promise.all([
        searchAllRooms(params.checkIn, params.checkOut, params.adults, params.children, 0, params.hotelQuery, params.propertyType),
        isAuthenticated() ? getMyBookings(getGuestId()).catch(() => [] as Booking[]) : Promise.resolve([] as Booking[]),
      ]);
      if (result.some(room => !room.hotel_id || !room.hotel?.name)) throw new Error('Hotel catalogue is unavailable or needs updating.');
      setRooms(result);
      setSearched(true);
      setConflictBookings(myBookings.filter(booking => ACTIVE_STATUSES.has(booking.status) && datesOverlap(params.checkIn, params.checkOut, booking.checkIn, booking.checkOut)));
    } catch (err: unknown) { setError(err instanceof Error ? err.message : 'Search failed'); }
    finally { setLoading(false); }
  }
  function set<K extends keyof typeof params>(field: K, value: typeof params[K]) { setParams({ ...params, [field]: value }); }
  const hotelGroups = groupByHotel(rooms);
  const totalPages = Math.ceil(hotelGroups.length / HOTELS_PER_PAGE);
  const currentPage = Math.max(1, Math.min(page, totalPages || 1));
  const visibleHotels = hotelGroups.slice((currentPage - 1) * HOTELS_PER_PAGE, currentPage * HOTELS_PER_PAGE);
  const query = params.hotelQuery.trim().toLocaleLowerCase();
  const cities = Array.from(new Set(hotels.map(hotel => hotel.city).filter(Boolean))).sort((a, b) => a.localeCompare(b));
  const suggestions = (query ? [...cities, ...hotels.map(hotel => hotel.name)] : cities)
    .filter((value, index, values) => value.toLocaleLowerCase().includes(query) && values.indexOf(value) === index);
  const pagination = totalPages > 1 && <nav className="search-pagination" aria-label="Search result pages">
    <button type="button" disabled={currentPage === 1} onClick={() => setPage(currentPage - 1)}>← Previous</button>
    <span aria-live="polite">Page {currentPage} of {totalPages}</span>
    <button type="button" disabled={currentPage === totalPages} onClick={() => setPage(currentPage + 1)}>Next →</button>
  </nav>;

  return <div className="page">
    <h1>Find a hotel</h1>
    <form className="search-form" onSubmit={handleSearch}>
      <div className="hotel-query-field">
        <label htmlFor="hotel-query">City or hotel name</label>
        <input id="hotel-query" role="combobox" autoComplete="off" aria-autocomplete="list" aria-expanded={suggestionsOpen && suggestions.length > 0} aria-controls="hotel-suggestions" aria-activedescendant={suggestionsOpen && activeSuggestion >= 0 ? `hotel-suggestion-${activeSuggestion}` : undefined} value={params.hotelQuery} placeholder="e.g. Paris, Dubai, Maison Lumiere" onFocus={() => setSuggestionsOpen(true)} onBlur={() => setSuggestionsOpen(false)} onChange={e => { set('hotelQuery', e.target.value); setActiveSuggestion(-1); setSuggestionsOpen(true); }} onKeyDown={e => {
          if (e.key === 'ArrowDown' && suggestions.length) { e.preventDefault(); setSuggestionsOpen(true); setActiveSuggestion(index => Math.min(index + 1, suggestions.length - 1)); }
          if (e.key === 'ArrowUp' && suggestions.length) { e.preventDefault(); setActiveSuggestion(index => Math.max(index - 1, 0)); }
          if (e.key === 'Escape') { setSuggestionsOpen(false); setActiveSuggestion(-1); }
          if (e.key === 'Enter' && suggestionsOpen && activeSuggestion >= 0 && suggestions[activeSuggestion]) { e.preventDefault(); set('hotelQuery', suggestions[activeSuggestion]); setSuggestionsOpen(false); setActiveSuggestion(-1); }
        }} />
        {suggestionsOpen && suggestions.length > 0 && <ul id="hotel-suggestions" className="hotel-suggestions" role="listbox">{suggestions.map((value, index) => <li id={`hotel-suggestion-${index}`} key={value} role="option" aria-selected={index === activeSuggestion} onMouseDown={e => e.preventDefault()} onClick={() => { set('hotelQuery', value); setSuggestionsOpen(false); setActiveSuggestion(-1); }}>{value}</li>)}</ul>}
      </div>
      <label>Property type<select value={params.propertyType} onChange={e => set('propertyType', e.target.value as PropertyType | '')}><option value="">All types</option>{Object.entries(PROPERTY_TYPE_LABEL).map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select></label>
      <label>Check-in<input type="date" value={params.checkIn} min={today()} onChange={e => set('checkIn', e.target.value)} required /></label>
      <label>Check-out<input type="date" value={params.checkOut} min={params.checkIn} onChange={e => set('checkOut', e.target.value)} required /></label>
      <label>Adults<input type="number" value={params.adults} min={1} max={10} onChange={e => set('adults', +e.target.value)} required /></label>
      <label>Children<input type="number" value={params.children} min={0} max={10} onChange={e => set('children', +e.target.value)} /></label>
      <button type="submit" disabled={loading}>{loading ? 'Searching…' : 'Search hotels'}</button>
    </form>
    {error && <p className="error">{error}</p>}
    {conflictBookings.length > 0 && <div className="conflict-banner"><strong>⚠ You already have a booking for these dates.</strong></div>}
    {rooms.length === 0 && !loading && !error && <p className="hint">{searched ? 'No hotels or available accommodation found for your search.' : 'Enter dates, then search by city or hotel name.'}</p>}
    {hotelGroups.length > 0 && <p className="hint" aria-live="polite">Showing {(currentPage - 1) * HOTELS_PER_PAGE + 1}–{Math.min(currentPage * HOTELS_PER_PAGE, hotelGroups.length)} of {hotelGroups.length} properties</p>}
    {pagination}
    <div className="hotel-results">{visibleHotels.map(hotelRooms => {
      const hotel = hotelRooms[0].hotel; const hotelId = hotel.id; const preview = hotelRooms.slice(0, 3);
      const location = [hotel.city, hotel.country, hotel.address].filter(Boolean).join(', ');
      const image = hotel.images?.find(photo => photo.is_primary) ?? hotel.images?.[0];
      return <article key={hotelId} className="hotel-result-card">
        <Link to={`/hotels/${hotelId}`} className="hotel-card-link">
          {image ? <img className="hotel-card-image" src={image.url} alt={image.title || hotel.name} loading="lazy" /> : <div className="hotel-card-image hotel-card-placeholder" aria-hidden="true">⌂</div>}
          <div className="hotel-card-info"><span className="hotel-card-eyebrow">{PROPERTY_TYPE_LABEL[hotel.property_type] ?? 'Property'} · {hotel.city} · {hotel.country}</span><h2>{hotel.name}</h2><p>{location}</p><span className="hotel-card-action">View property &amp; rooms →</span></div>
        </Link>
        <details className="hotel-availability" open={expandedHotels.includes(hotelId)} onToggle={event => { const open = event.currentTarget.open; setExpandedHotels(current => open ? (current.includes(hotelId) ? current : [...current, hotelId]) : current.filter(id => id !== hotelId)); }}><summary>Show {preview.length} of {hotelRooms.length} available options and prices</summary><ul>{preview.map(room => <li key={room.id}><span>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type]} {room.room_number} · {room.room_type}</span><strong>{formatPrice(room)}</strong></li>)}</ul></details>
      </article>;
    })}</div>
    {pagination}
  </div>;
}
