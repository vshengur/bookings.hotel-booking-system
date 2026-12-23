import { useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { catalogue, createDraft, GatewayError, publishDraft, saveRate, type CatalogueData, type Draft, type Listing } from '../api/gateway';
import { useAuth } from '../useAuth';
import { ACCOMMODATION_TYPE_LABEL, PROPERTY_TYPE_LABEL, type AccommodationType, type Hotel, type PropertyType, type Room } from '../types';
import Icon from '../components/Icon';
import PropertyImage from '../components/PropertyImage';
import ListingEditor from './ListingEditor';
import { amenityFields } from '../amenities';
import AmenityEditor from './AmenityEditor';
import AccountRoles from './AccountRoles';
import MissingRates from './MissingRates';
import PropertyAccess from './PropertyAccess';
import StayRegister from './StayRegister';
import OccupancyBoard from './OccupancyBoard';
import RoomCalendar from './RoomCalendar';
import './catalogue.css';

type Editor = { kind: 'property' } | { kind: 'unit'; hotel: Hotel } | { kind: 'rate'; room: Room };
const money = (amount: number, currency = 'EUR') => new Intl.NumberFormat('en-IE', { style: 'currency', currency }).format(amount);

const reader = (fields: FormData) => (key: string) => String(fields.get(key) ?? '').trim();
function propertyFields(read: ReturnType<typeof reader>) {
  return {
    name: read('name'), property_type: read('property_type') as PropertyType, city: read('city'),
    country: read('country'), address: read('address'),
  };
}
function roomFields(fields: FormData) {
  const read = reader(fields);
  return {
    amenities: amenityFields(fields),
    room_number: read('number'), room_type: read('type'), capacity: Number(read('capacity')),
    bed_type: read('beds'), floor: Number(read('floor')), size: Number(read('size')), description: read('description'),
  };
}
function draftFrom(form: HTMLFormElement, edit: Exclude<Editor, { kind: 'rate' }>): Draft {
  const fields = new FormData(form);
  const read = reader(fields);
  return {
    ...(edit.kind === 'unit' ? { hotel_id: edit.hotel.id } : { property: { ...propertyFields(read), photo: read('photo') } }),
    room: {
      ...roomFields(fields), accommodation_type: read('kind') as AccommodationType,
      images: read('roomPhoto') ? [{ url: read('roomPhoto'), is_primary: true }] : [],
    },
  };
}

function PropertyFields({ hotel }: { hotel?: Hotel }) {
  return <section className="studio-panel studio-grid">
    <h2>Property details</h2>
    <label>Property name<input name="name" defaultValue={hotel?.name} required pattern=".*\S.*" maxLength={200} placeholder="e.g. Alder House" /></label>
    <label>Property type<select name="property_type" defaultValue={hotel?.property_type}>{Object.entries(PROPERTY_TYPE_LABEL).map(([key, name]) =>
      <option key={key} value={key}>{name}</option>)}</select></label>
    <label>City<input name="city" defaultValue={hotel?.city} required maxLength={100} /></label>
    <label>Country<input name="country" defaultValue={hotel?.country} required maxLength={100} /></label>
    <label className="wide">Street address<input name="address" defaultValue={hotel?.address} required maxLength={300} /></label>
    {!hotel && <label className="wide">Cover photo URL (optional)<input name="photo" type="url" pattern="https://.+" maxLength={1000} placeholder="https://…" /></label>}
  </section>;
}

function RoomFields({ room, title }: { room?: Room; title: string }) {
  return <section className="studio-panel studio-grid">
    <h2>{title}</h2>
    <label>Accommodation<select name="kind" defaultValue={room?.accommodation_type} disabled={!!room}>{Object.entries(ACCOMMODATION_TYPE_LABEL).map(([key, name]) =>
      <option key={key} value={key}>{name}</option>)}</select></label>
    <label>Number or name<input name="number" defaultValue={room?.room_number} required maxLength={50} placeholder="e.g. 101" /></label>
    <label>Room type<input name="type" defaultValue={room?.room_type} required maxLength={50} list="room-types" placeholder="e.g. Double" /></label>
    <datalist id="room-types">{['Single', 'Double', 'Twin', 'Suite', 'Deluxe', 'Penthouse'].map(type => <option key={type}>{type}</option>)}</datalist>
    <label>Beds<input name="beds" defaultValue={room?.bed_type} maxLength={100} required placeholder="e.g. 1 king bed" /></label>
    <label>Guests<input name="capacity" defaultValue={room?.capacity ?? 2} type="number" min="1" max="20" required /></label>
    <label>Floor<input name="floor" defaultValue={room?.floor ?? 1} type="number" min="-10" max="250" required /></label>
    <label>Size (m²)<input name="size" defaultValue={room?.size} type="number" min="0.01" max="99999999" step="0.01" required /></label>
    {!room && <label>Room photo URL (optional)<input name="roomPhoto" type="url" pattern="https://.+" maxLength={1000} placeholder="https://…" /></label>}
    <label className="wide">Description<textarea name="description" defaultValue={room?.description} rows={3} maxLength={2000} placeholder="What makes this stay special?" /></label>
  </section>;
}

export default function Catalogue() {
  const { sub: owner, role } = useAuth().user!;
  const admin = role === 'admin';
  const [tool, setTool] = useState<'roles' | 'rates' | 'stays'>();
  const [showAccess, setShowAccess] = useState(false);
  const [data, setData] = useState<CatalogueData>();
  const [selected, setSelected] = useState(0);
  const [edit, setEdit] = useState<Editor>();
  const [listing, setListing] = useState<Listing>();
  const [boardStart, setBoardStart] = useState('');
  const [focusDay, setFocusDay] = useState('');
  const [calendar, setCalendar] = useState<Room>();
  const [amount, setAmount] = useState('');
  const [nights, setNights] = useState(3);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let current = true;
    catalogue().then(result => { if (current) setData(result); })
      .catch(() => { if (current) setError('Could not load properties and rates. Check your access and sign in again.'); });
    return () => { current = false; };
  }, [attempt]);
  const hotel = data?.hotels.find(h => h.id === selected) ?? data?.hotels[0];
  const rooms = data?.rooms.filter(r => r.hotel_id === hotel?.id) ?? [];
  const rateFor = (room: Room) => data?.rates.find(rate => rate.roomId === room.id);
  const currentRate = edit?.kind === 'rate' ? rateFor(edit.room) : undefined;
  const currency = currentRate?.currency ?? 'EUR';
  const draftCount = data?.rooms.filter(r => !r.is_active).length ?? 0;
  function open(next?: Editor) {
    setEdit(next);
    setError('');
    setNotice('');
    setAmount(next?.kind === 'rate' ? String(rateFor(next.room)?.basePrice ?? '') : '');
    window.scrollTo({ top: 0 });
  }
  function openListing(next?: Listing) {
    open();
    setListing(next);
    if (hotel) setSelected(hotel.id);
  }
  async function refreshListing(saved: boolean) {
    try { sessionStorage.removeItem('hotel_search_results'); } catch { /* optional cache */ }
    openListing();
    setData(undefined);
    setNotice(saved ? 'Listing saved.' : 'Catalogue refreshed. Review the latest details before editing.');
    try {
      setData(await catalogue());
    } catch {
      setError((saved ? 'Changes saved. ' : '') + 'Could not reload the catalogue.');
    }
  }
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!edit || busy) return;
    const form = event.currentTarget;
    setBusy(true);
    setError('');
    let room = edit.kind === 'rate' ? edit.room : undefined;
    try {
      if (edit.kind !== 'rate') room = await createDraft(owner, draftFrom(form, edit));
      if (!room) throw new Error();
      setSelected(room.hotel_id);
      await saveRate(owner, room, Number(amount), currentRate);
      if (!room.is_active) await publishDraft(owner, room.id);
      try { sessionStorage.removeItem('hotel_search_results'); } catch { /* optional cache */ }
      setEdit(undefined);
      window.scrollTo({ top: 0 });
      setNotice(room.is_active ? 'Nightly rate saved.' : 'Published. Guests can now find this stay.');
      setData(await catalogue());
    } catch (err) {
      const latest = await catalogue().catch(() => undefined);
      if (latest) {
        setData(latest);
        if (!admin && hotel && !latest.hotels.some(h => h.id === hotel.id)) {
          open();
          setError('This property is no longer assigned to you.');
          return;
        }
      }
      if (room && latest) {
        const saved = latest.rooms.find(r => r.id === room?.id);
        if (saved) setEdit({ kind: 'rate', room: saved });
      }
      setError(err instanceof GatewayError && err.status === 409 && !room
        ? 'Check for a duplicate property or room number. Entire homes cannot be mixed with rooms or villas.'
        : !latest ? 'Could not verify the result. Reload the catalogue before retrying.'
        : room && !room.is_active ? 'Check the saved rate and publication status below before retrying.'
        : 'Could not save. Check your details and access, then try again.');
    } finally { setBusy(false); }
  }
  if (!data) return <div role="status">{error || 'Loading properties…'} {error && <button onClick={() => { setError(''); setAttempt(n => n + 1); }}>Retry</button>}</div>;
  function closeTool() {
    setTool(undefined);
    open();
  }
  if (tool === 'roles' && admin) return <AccountRoles owner={owner} hotels={data.hotels} close={closeTool} />;
  const rated = new Set(data.rates.map(rate => rate.roomId));
  const missing = data.rooms.filter(room => !rated.has(room.id));
  if (tool === 'rates') return <MissingRates owner={owner} rooms={missing} hotels={data.hotels} close={closeTool}
    reload={message => {
      try { sessionStorage.removeItem('hotel_search_results'); } catch { /* optional cache */ }
      closeTool();
      setNotice(message);
      setData(undefined);
      setAttempt(n => n + 1);
    }} />;
  function refreshProperties() {
    setCalendar(undefined);
    setTool(undefined);
    setBoardStart('');
    setFocusDay('');
    open();
    setData(undefined);
    setAttempt(n => n + 1);
  }
  if (tool === 'stays' && hotel) return <StayRegister owner={owner} hotel={hotel} close={refreshProperties} />;
  if (boardStart && hotel && !calendar) return <OccupancyBoard key={hotel.id + ':' + boardStart}
    owner={owner} hotel={hotel} start={boardStart} change={setBoardStart} close={refreshProperties}
    inspect={(id, day) => {
      const room = rooms.find(r => r.id === id);
      if (!room) { refreshProperties(); return; }
      open();
      setFocusDay(day);
      setCalendar(room);
    }} />;
  if (calendar && hotel) return <RoomCalendar focusDay={focusDay} owner={owner} room={calendar} hotel={hotel}
    rate={rateFor(calendar)}
    onRate={updated => setData({ ...data, rates: data.rates.map(r => r.id === updated.id ? updated : r) })}
    reload={refreshProperties}
    close={() => { setCalendar(undefined); setFocusDay(''); open(); }} />;
  if (listing) return <ListingEditor owner={owner} listing={listing} cancel={() => openListing()} refresh={refreshListing}
    readFields={fields => listing.kind === 'property' ? propertyFields(reader(fields)) : roomFields(fields)}>
    {listing.kind === 'property' ? <PropertyFields hotel={listing.item} /> : <><RoomFields room={listing.item} title={hotel!.name} /><AmenityEditor existing={listing.item.amenities} /></>}
  </ListingEditor>;
  const publish = edit?.kind !== 'rate' || !edit.room.is_active;
  return <div className="studio">
    <div className="studio-top">
      <div><small>{admin ? 'Property management' : 'Manager workspace'}</small>
        <h1>{!edit ? (admin ? 'Properties & rates' : 'My properties') : edit.kind === 'property' ? 'New property' : edit.kind === 'unit' ? 'Add accommodation' :
          publish ? 'Publish accommodation' : 'Edit nightly rate'}</h1></div>
      {edit ? <button disabled={busy} onClick={() => open()}>← Back to properties</button> :
        admin ? <button className="primary-btn" onClick={() => open({ kind: 'property' })}>+ New property</button> :
        <button onClick={() => { setData(undefined); setError(''); setNotice(''); setAttempt(n => n + 1); }}>Refresh access</button>}
    </div>
    {notice && <p className="studio-success" role="status">{notice} {rooms.some(r => r.is_active) && <Link to={`/hotels/${selected}`}>View as guest →</Link>}</p>}
    {!edit ? <>
      <div className="studio-stats">{data.hotels.length} {data.hotels.length === 1 ? 'property' : 'properties'} · {data.rooms.length - draftCount} published · {draftCount} {draftCount === 1 ? 'draft' : 'drafts'}</div>
      <div className="studio-tools">
        <button onClick={() => { open(); setTool('rates'); }}><Icon name="dates" /><span>Missing rates
          <em>{missing.length ? 'Set nightly prices in bulk' : 'All rooms have a rate'}</em></span><b>{missing.length}</b></button>
        {admin && <button onClick={() => { open(); setShowAccess(false); setTool('roles'); }}><Icon name="guests" />
          <span>Account roles<em>Review managers and guests</em></span><Icon name="arrow" /></button>}
      </div>
      <section className="studio-panel">
        {!admin && !hotel ? <><h2>No properties assigned yet</h2><p>Ask an administrator to assign your property, then refresh access.</p></> : <label>Choose property<select value={hotel?.id ?? ''} onChange={event => { setSelected(Number(event.target.value)); setNotice(''); setShowAccess(false); }}>
          {data.hotels.map(h => <option key={h.id} value={h.id}>{h.name} · {h.city}{data.rooms.some(r => r.hotel_id === h.id && !r.is_active) ? ' · Draft' : ''}</option>)}
        </select></label>}
        {hotel && <div className="studio-property"><div className="studio-photo"><PropertyImage hotel={hotel} /></div>
          <div><small>{PROPERTY_TYPE_LABEL[hotel.property_type]}</small><h2>{hotel.name}</h2>
            <p><Icon name="pin" size={16} /> {hotel.address}, {hotel.city}, {hotel.country}</p></div>
          <div className="studio-actions">
            <button className="primary-btn" onClick={() => {
              open();
              setSelected(hotel.id);
              setShowAccess(false);
              setBoardStart(new Date().toISOString().slice(0, 10));
            }}><Icon name="dates" size={16} /> Occupancy</button>
            <button onClick={() => { open(); setSelected(hotel.id); setShowAccess(false); setTool('stays'); }}>
              <Icon name="suitcase" size={16} /> Stay register</button>
            {admin && <button aria-expanded={showAccess} onClick={() => setShowAccess(v => !v)}>Manage access</button>}
            <button onClick={() => openListing({ kind: 'property', item: hotel })}>Edit property</button>
            <button onClick={() => open({ kind: 'unit', hotel })}>+ Add accommodation</button>
          </div>
        </div>}
        {admin && hotel && showAccess && <PropertyAccess key={hotel.id} hotel={hotel} owner={owner} />}
        {rooms.map(room => {
          const rate = rateFor(room);
          return <div className="studio-row" key={room.id}>
            <div><strong>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type]} {room.room_number} · {room.room_type}</strong>
              <p>{room.capacity} guests · {room.size} m² · {room.is_active ? 'Published' : 'Draft'}</p></div>
            <div>{rate ? <><strong>{money(rate.basePrice, rate.currency)}</strong> / night</> : room.is_active ? 'Test rate' : 'No rate'}</div>
            <div className="studio-actions">
              <button onClick={() => { open(); setSelected(room.hotel_id); setCalendar(room); }}><Icon name="dates" size={16} /> Calendar</button>
              <button onClick={() => openListing({ kind: 'unit', item: room })}>Edit details</button>
              <button onClick={() => open({ kind:'rate', room })}>{!room.is_active ? 'Finish draft' : rate ? 'Edit rate' : 'Set rate'}</button>
            </div>
          </div>;
        })}
        {!rooms.length && <p>Add your first accommodation to start taking bookings.</p>}
      </section>
    </> : <form className="studio-editor" onSubmit={submit}>
      <fieldset disabled={busy}>{edit.kind !== 'rate' ? <>
        {edit.kind === 'property' && <PropertyFields />}
        <RoomFields title={edit.kind === 'property' ? 'First accommodation' : edit.hotel.name} />
        <AmenityEditor />
      </> :
        <section className="studio-panel"><small>{hotel?.name}</small><h2>{edit.room.room_number} · {edit.room.room_type}</h2>
          <p>{edit.room.is_active ? 'Published' : 'Draft'} · {currentRate ? money(currentRate.basePrice, currency) + ' per night' : 'No custom rate yet'}</p>
          <p>New bookings use the updated price. Existing bookings keep their original total.</p></section>}
      </fieldset>
      <aside className="studio-panel studio-price">
        <h2>Nightly rate</h2>
        <label>Price per night ({currency})<input required type="number" min="0.01" max="99999999.99" step="0.01" value={amount}
          onChange={event => setAmount(event.target.value)} placeholder="0.00" disabled={busy} /></label>
        <div className="stay-estimate"><small>Stay preview</small>
          <div><button type="button" disabled={nights === 1} aria-label="Remove night" onClick={() => setNights(n => n - 1)}>−</button>
            {nights} {nights === 1 ? 'night' : 'nights'}
            <button type="button" disabled={nights === 30} aria-label="Add night" onClick={() => setNights(n => n + 1)}>+</button></div>
          <output>{Number(amount) > 0 ? money(Math.round(Number(amount) * 100) * nights / 100, currency) : '—'}</output>
        </div>
        {error && <p className="error" role="alert">{error}</p>}
        <button className="primary-btn" disabled={busy}>{busy ? 'Saving…' : publish ? 'Save & publish' : 'Save rate'}</button>
      </aside>
    </form>}
    {!edit && error && <p role="alert" className="error">{error}</p>}
  </div>;
}
