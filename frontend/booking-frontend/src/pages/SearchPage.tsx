import { amenityOptions, hasAmenities, label } from '../amenities';
import Icon from '../components/Icon';
import GuestsField from '../components/GuestsField';
import FeaturedHotels from '../components/FeaturedHotels';
import PropertyImage from '../components/PropertyImage';
import { maxStay, useNightlyRate } from '../useNightlyRate';
import { defaultPrices, groupStays, validBudget, type PriceFilter } from '../stayPrices';
import { useEffect, useMemo, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { getHotels, getMyBookings, searchAllRooms } from '../api/gateway';
import { useSearch } from '../useSearch';
import { getGuestId, isAuthenticated } from '../auth';
import { ACCOMMODATION_TYPE_LABEL, PROPERTY_TYPE_LABEL, type PropertyType, type Booking, type BookingStatus, type Hotel, type Room } from '../types';

const nextDay = (day: string) => day ? new Date(Date.parse(day) + 86400000).toISOString().slice(0, 10) : '';
const today = () => new Date().toISOString().slice(0, 10);
const ACTIVE_STATUSES = new Set<BookingStatus>(['Created', 'Pending', 'AwaitingPayment', 'Reserved', 'Confirmed']);
const RESULTS_KEY = 'hotel_search_results';
const HOTELS_PER_PAGE = 5;

interface SavedResults {
  rooms: Room[];
  criteria: string;
  searched: boolean;
  expandedHotels: number[];
  page?: number;
  filters?: PriceFilter;
  amenities?: string[];
}

function readResults(criteria: string): SavedResults {
  try {
    const saved = sessionStorage.getItem(RESULTS_KEY);
    const parsed = saved && JSON.parse(saved) as SavedResults;
    if (parsed && parsed.criteria === criteria && Array.isArray(parsed.rooms)) return parsed;
  } catch { /* Ignore invalid or unavailable storage. */ }
  return { rooms: [], criteria, searched: false, expandedHotels: [] };
}

function datesOverlap(aIn: string, aOut: string, bIn: string, bOut: string): boolean { return aIn < bOut && aOut > bIn; }
export default function SearchPage() {
  const { state } = useLocation();
  const pricing = useNightlyRate();
  function formatPrice(room: Room) {
    if (pricing.error) return 'Price unavailable';
    if (!pricing.ready) return 'Loading price…';
    const { total, amounts, currency, simulated } = rates.get(room.id)!;
    return `${total.toFixed(2)} ${currency} · ${amounts.length} ${amounts.length === 1 ? 'night' : 'nights'}${simulated ? ' (test rate)' : ''}`;
  }
  const { params, setParams } = useSearch();
  const criteria = JSON.stringify(params);
  const [savedResults] = useState(() => readResults(criteria));
  const [rooms, setRooms] = useState<Room[]>(savedResults.rooms);
  const [hotels, setHotels] = useState<Hotel[]>([]);
  const [conflictBookings, setConflictBookings] = useState<Booking[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [searched, setSearched] = useState(savedResults.searched);
  const [expandedHotels, setExpandedHotels] = useState<number[]>(savedResults.expandedHotels ?? []);
  const [page, setPage] = useState(savedResults.page ?? 1);
  const [filters, setFilters] = useState(savedResults.filters ?? defaultPrices);
  const [amenities, setAmenities] = useState<string[]>(savedResults.amenities ?? []);
  const [showMore, setShowMore] = useState(false);
  function updateAmenities(next: string[]) {
    setAmenities(next);
    setPage(1);
    setExpandedHotels([]);
  }
  function updatePrices(next: PriceFilter) {
    setFilters(next);
    setPage(1);
    setExpandedHotels([]);
  }
  const [suggestionsOpen, setSuggestionsOpen] = useState(false);
  const [activeSuggestion, setActiveSuggestion] = useState(-1);

  useEffect(() => {
    void getHotels().then(response => setHotels(response.hotels ?? [])).catch(() => setError('Hotel catalogue is unavailable. Please try again later.'));
  }, []);

  useEffect(() => {
    if (!searched || !isAuthenticated()) return;
    let current = true;
    void getMyBookings(getGuestId()).then(bookings => {
      if (current) setConflictBookings(bookings.filter(booking => ACTIVE_STATUSES.has(booking.status) &&
        datesOverlap(params.checkIn, params.checkOut, booking.checkIn, booking.checkOut)));
    }).catch(() => { /* The inventory check still runs when creating a booking. */ });
    return () => { current = false; };
  }, [searched, params.checkIn, params.checkOut]);

  useEffect(() => {
    try {
      sessionStorage.setItem(RESULTS_KEY, JSON.stringify({ rooms, criteria, searched, expandedHotels, page, filters, amenities }));
    } catch { /* Search remains usable without browser storage. */ }
  }, [rooms, criteria, searched, expandedHotels, page, filters, amenities]);

  async function handleSearch(e: React.FormEvent) {
    e.preventDefault(); setError(''); setConflictBookings([]); setRooms([]); setSearched(false); setExpandedHotels([]); setPage(1); setLoading(true);
    try {
      if ((Date.parse(params.checkOut) - Date.parse(params.checkIn)) / 86400000 > maxStay)
        throw new Error(`Choose up to ${maxStay} nights.`);
      pricing.reload();
      const result = await searchAllRooms(params.checkIn, params.checkOut, params.adults, params.children, 0, params.hotelQuery, params.propertyType);
      if (result.some(room => !room.hotel_id || !room.hotel?.name)) throw new Error('Hotel catalogue is unavailable or needs updating.');
      setRooms(result);
      setSearched(true);
    } catch (err: unknown) { setError(err instanceof Error ? err.message : 'Search failed'); }
    finally { setLoading(false); }
  }
  function clearResults() {
    setSearched(false);
    setFilters(defaultPrices);
    setAmenities([]);
    setShowMore(false);
    setRooms([]);
    setConflictBookings([]);
    setError('');
  }
  function set<K extends keyof typeof params>(field: K, value: typeof params[K]) {
    const updated = { ...params, [field]: value };
    if (field === 'checkIn' && updated.checkOut <= updated.checkIn) updated.checkOut = nextDay(updated.checkIn);
    setParams(updated);
    clearResults();
  }
  const { ready, rate } = pricing;
  const rates = useMemo(() => new Map(ready ? rooms.map(room => [room.id, rate(room)] as const) : []),
    [rooms, rate, ready]);
  const currencies = [...new Set(Array.from(rates.values(), value => value.currency))].sort();
  const currency = filters.currency || (currencies.length === 1 ? currencies[0] : '');
  const nights = rates.get(rooms[0]?.id)?.amounts.length;
  const valid = validBudget(filters);
  const active = !!(filters.min || filters.max || filters.currency || filters.order !== 'default');
  const applied = ready && valid && currency && active ? { ...filters, currency } : defaultPrices;
  const waitingForBudget = active && !ready && !pricing.error;
  const options = amenityOptions(rooms, amenities);
  const visibleOptions = options.filter(([name], index) => showMore || index < 5 || amenities.includes(name));
  const matching = amenities.length ? rooms.filter(room => hasAmenities(room, amenities)) : rooms;
  const hotelGroups = waitingForBudget ? [] : groupStays(matching, rates, applied);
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

  return <div className="page search-page">
    {state?.deletionPending && !isAuthenticated() && <p role="status" className="closed-message">You’re signed out. We’ll finish deleting your hotel account automatically.</p>}
    {state?.accountDeleted && !isAuthenticated() && <p role="status" className="closed-message">Your hotel account has been deleted. You are signed out.</p>}
    <section className="coast" aria-labelledby="search-title">
      <div className="coast-copy">
        <span className="overline">Hotels &amp; holiday homes</span>
        <h1 id="search-title">Find your <em>next stay</em></h1>
        <p>From city breaks to quiet escapes by the sea.</p>
      </div>
    </section>
    <form className="stay-search" onSubmit={handleSearch} aria-label="Find accommodation">
      <fieldset className="search-form" disabled={loading}>
      <div className="hotel-query-field">
        <label htmlFor="hotel-query" className="field-caption"><Icon name="pin" size={16}/>Destination</label>
        <input id="hotel-query" role="combobox" autoComplete="off" aria-autocomplete="list" aria-expanded={suggestionsOpen && suggestions.length > 0} aria-controls="hotel-suggestions" aria-activedescendant={suggestionsOpen && activeSuggestion >= 0 ? `hotel-suggestion-${activeSuggestion}` : undefined} value={params.hotelQuery} placeholder="City or hotel name" onFocus={() => setSuggestionsOpen(true)} onBlur={() => setSuggestionsOpen(false)} onChange={e => { set('hotelQuery', e.target.value); setActiveSuggestion(-1); setSuggestionsOpen(true); }} onKeyDown={e => {
          if (e.key === 'ArrowDown' && suggestions.length) { e.preventDefault(); setSuggestionsOpen(true); setActiveSuggestion(index => Math.min(index + 1, suggestions.length - 1)); }
          if (e.key === 'ArrowUp' && suggestions.length) { e.preventDefault(); setActiveSuggestion(index => Math.max(index - 1, 0)); }
          if (e.key === 'Escape') { setSuggestionsOpen(false); setActiveSuggestion(-1); }
          if (e.key === 'Enter' && suggestionsOpen && activeSuggestion >= 0 && suggestions[activeSuggestion]) { e.preventDefault(); set('hotelQuery', suggestions[activeSuggestion]); setSuggestionsOpen(false); setActiveSuggestion(-1); }
        }} />
        {suggestionsOpen && suggestions.length > 0 && <ul id="hotel-suggestions" className="hotel-suggestions" role="listbox">{suggestions.map((value, index) => <li id={`hotel-suggestion-${index}`} key={value} role="option" aria-selected={index === activeSuggestion} onMouseDown={e => e.preventDefault()} onClick={() => { set('hotelQuery', value); setSuggestionsOpen(false); setActiveSuggestion(-1); }}>{value}</li>)}</ul>}
      </div>
      <label className="property-type"><span className="field-caption"><Icon name="hotel" size={16}/>Property type</span><select value={params.propertyType} onChange={e => set('propertyType', e.target.value as PropertyType | '')}><option value="">All types</option>{Object.entries(PROPERTY_TYPE_LABEL).map(([value, label]) => <option key={value} value={value}>{label}</option>)}</select></label>
      <label><span className="field-caption"><Icon name="dates" size={16}/>Check-in</span><input type="date" value={params.checkIn} min={today()} onChange={e => set('checkIn', e.target.value)} required /></label>
      <label><span className="field-caption"><Icon name="dates" size={16}/>Check-out</span><input type="date" value={params.checkOut} min={nextDay(params.checkIn)} onChange={e => set('checkOut', e.target.value)} required /></label>
      <GuestsField adults={params.adults} children={params.children} change={set} />
      <button className="search-now" type="submit" aria-label="Search hotels">
        <Icon name="search" />{loading ? 'Searching…' : 'Search'}
      </button>
      </fieldset>
    </form>
    {error && <p className="error">{error}</p>}
    {conflictBookings.length > 0 && <div className="conflict-banner"><strong>⚠ You already have a booking for these dates.</strong></div>}
    {loading && <div className="search-loading" role="status">Checking availability…</div>}
    {!searched && !loading && !error && <FeaturedHotels hotels={hotels} />}
    {searched && <div className="section-line">
      <h2 aria-live="polite">{waitingForBudget ? 'Checking your budget…' : hotelGroups.length ? `${hotelGroups.length} ${hotelGroups.length === 1 ? 'property' : 'properties'} available` : amenities.length ? 'No stays match your filters' : rooms.length ? 'No stays match your budget' : 'No available stays'}</h2>
      <button className="back-btn" onClick={clearResults}>Back to explore</button>
    </div>}
    {searched && rooms.length > 0 && (pricing.error ?
      <p className="hint" role="alert">Prices unavailable. Showing options without a budget filter. <button onClick={pricing.reload}>Retry prices</button></p> :
      !ready ? <p className="hint" role="status">Checking stay totals…</p> :
      <section className="price-controls" aria-label="Filter by stay total">
        <div><strong>Stay total</strong><span>Per room · {nights} {nights === 1 ? 'night' : 'nights'}</span></div>
        {(currencies.length > 1 || (filters.currency && !currencies.includes(filters.currency))) &&
          <label>Currency<select value={filters.currency} onChange={e => updatePrices({ ...defaultPrices, currency: e.target.value })}>
            <option value="">All</option>{Array.from(new Set([...currencies, filters.currency])).filter(Boolean).map(c => <option key={c}>{c}</option>)}
          </select></label>}
        {(['min', 'max'] as const).map(key => <label key={key}>{key === 'min' ? 'Min' : 'Max'} {currency}
          <input inputMode="decimal" placeholder={key === 'min' ? '0' : 'Any'} disabled={!currency} value={filters[key]}
            aria-invalid={!valid} onChange={e => updatePrices({ ...filters, [key]: e.target.value.replace(',', '.') })} />
        </label>)}
        <label className="price-order">Sort properties<select disabled={!currency} value={filters.order}
          onChange={e => updatePrices({ ...filters, order: e.target.value as PriceFilter['order'] })}>
          <option value="default">Default order</option><option value="low">Lowest price first</option><option value="high">Highest price first</option>
        </select></label>
        <button disabled={!active} onClick={() => updatePrices(defaultPrices)}>Reset</button>
        {!currency && <p>Choose a currency to compare prices.</p>}
        {!valid && <p className="error" role="alert">Use up to two decimals and a maximum at least as high as the minimum. Showing all stays.</p>}
      </section>)}
    {searched && options.length > 0 && <section className="amenity-search" aria-label="Filter by amenities">
      <div className="amenity-caption"><strong>Amenities</strong>
        <span>{amenities.length ? 'All selected in one room' : 'Available rooms per amenity'}</span>
        {!!amenities.length && <button onClick={() => updateAmenities([])}>Clear amenities</button>}
      </div>
      <div className="amenity-pills">
        {visibleOptions.map(([name, count]) => {
          const checked = amenities.includes(name);
          return <button key={name} aria-pressed={checked} onClick={() => updateAmenities(
            checked ? amenities.filter(item => item !== name) : [...amenities, name])}>
            {checked && <span aria-hidden="true">✓</span>} {label(name)} <b>{count}</b>
          </button>;
        })}
        {options.length > 5 && <button className="amenity-more" aria-expanded={showMore}
          onClick={() => setShowMore(!showMore)}>{showMore ? 'Show less' : 'All amenities'}</button>}
      </div>
    </section>}
    {searched && rooms.length > 0 && !waitingForBudget && !hotelGroups.length && <p className="hint">
      {amenities.length ? 'Try fewer amenities or a wider budget.' : 'Try a wider range or reset the price filters.'}
    </p>}
    {searched && !rooms.length && <p className="hint">Try different dates, fewer guests or another destination.</p>}
    {pagination}
    <div className="hotel-results" key={currentPage}>{visibleHotels.map(hotelRooms => {
      const hotel = hotelRooms[0].hotel; const hotelId = hotel.id;
      const best = ready ? hotelRooms.reduce((a, b) => rates.get(a.id)!.total <= rates.get(b.id)!.total ? a : b) : hotelRooms[0];
      const singleCurrency = !ready || hotelRooms.every(room => rates.get(room.id)!.currency === rates.get(best.id)!.currency);
      const preview = hotelRooms.slice(0, 3);
      if (ready && singleCurrency && !preview.includes(best)) preview[2] = best;
      return <article key={hotelId} className="hotel-result-card">
        <Link to={`/hotels/${hotelId}`} state={{ prices: applied, amenities }} className="hotel-card-link">
          <div className="hotel-card-image"><PropertyImage hotel={hotel} /></div>
          <div className="hotel-card-info">
            <span className="hotel-card-eyebrow">{PROPERTY_TYPE_LABEL[hotel.property_type] ?? 'Property'} · {hotel.city}, {hotel.country}</span>
            <h2>{hotel.name}</h2><p>{hotel.address}</p>
            <div className="result-price">
              <strong>{singleCurrency ? <>{pricing.ready && 'From '}{formatPrice(best)}</> : 'See nightly prices'}</strong>
              <span className="hotel-card-action">View rooms <Icon name="arrow" size={17}/></span>
            </div>
          </div>
        </Link>
        <details className="hotel-availability" open={expandedHotels.includes(hotelId)} onToggle={event => { const open = event.currentTarget.open; setExpandedHotels(current => open ? (current.includes(hotelId) ? current : [...current, hotelId]) : current.filter(id => id !== hotelId)); }}><summary>Show {preview.length} of {hotelRooms.length} available options and prices</summary><ul>{preview.map(room => <li key={room.id}><span>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type]} {room.room_number} · {room.room_type}</span><strong>{formatPrice(room)}</strong></li>)}</ul></details>
      </article>;
    })}</div>
    {pagination}
  </div>;
}
