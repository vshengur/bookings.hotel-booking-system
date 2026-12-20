import { useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { catalogue, createDraft, GatewayError, publishDraft, saveRate, type CatalogueData, type Draft } from '../api/gateway';
import { useAuth } from '../useAuth';
import { ACCOMMODATION_TYPE_LABEL, PROPERTY_TYPE_LABEL, type AccommodationType, type Hotel, type PropertyType, type Room } from '../types';
import Icon from '../components/Icon';
import PropertyImage from '../components/PropertyImage';
import './catalogue.css';

type Editor = { kind: 'property' } | { kind: 'unit'; hotel: Hotel } | { kind: 'rate'; room: Room };
const money = (amount: number, currency = 'EUR') => new Intl.NumberFormat('en-IE', { style: 'currency', currency }).format(amount);

function draftFrom(form: HTMLFormElement, edit: Exclude<Editor, { kind: 'rate' }>): Draft {
  const fields = new FormData(form);
  const read = (key: string) => String(fields.get(key) ?? '').trim();
  return {
    ...(edit.kind === 'unit' ? { hotel_id: edit.hotel.id } : { property: {
      name: read('name'), property_type: read('property_type') as PropertyType, city: read('city'),
      country: read('country'), address: read('address'), photo: read('photo'),
    } }),
    room: {
      room_number: read('number'), accommodation_type: read('kind') as AccommodationType, room_type: read('type'),
      capacity: Number(read('capacity')), bed_type: read('beds'), floor: Number(read('floor')), size: Number(read('size')),
      description: read('description'), images: read('roomPhoto') ? [{ url: read('roomPhoto'), is_primary: true }] : [],
    },
  };
}

function Details({ edit }: { edit: Exclude<Editor, { kind: 'rate' }> }) {
  return <>
    {edit.kind === 'property' && <section className="studio-panel studio-grid">
      <h2>Property details</h2>
      <label>Property name<input name="name" required pattern=".*\S.*" maxLength={200} placeholder="e.g. Alder House" /></label>
      <label>Property type<select name="property_type">{Object.entries(PROPERTY_TYPE_LABEL).map(([key, name]) =>
        <option key={key} value={key}>{name}</option>)}</select></label>
      <label>City<input name="city" required maxLength={100} /></label>
      <label>Country<input name="country" required maxLength={100} /></label>
      <label className="wide">Street address<input name="address" required maxLength={300} /></label>
      <label className="wide">Cover photo URL (optional)<input name="photo" type="url" pattern="https://.+" maxLength={1000} placeholder="https://…" /></label>
    </section>}
    <section className="studio-panel studio-grid">
      <h2>{edit.kind === 'property' ? 'First accommodation' : edit.hotel.name}</h2>
      <label>Accommodation<select name="kind">{Object.entries(ACCOMMODATION_TYPE_LABEL).map(([key, name]) =>
        <option key={key} value={key}>{name}</option>)}</select></label>
      <label>Number or name<input name="number" required maxLength={50} placeholder="e.g. 101" /></label>
      <label>Room type<input name="type" required maxLength={50} list="room-types" placeholder="e.g. Double" /></label>
      <datalist id="room-types">{['Single', 'Double', 'Twin', 'Suite', 'Deluxe', 'Penthouse'].map(type => <option key={type}>{type}</option>)}</datalist>
      <label>Beds<input name="beds" maxLength={100} required placeholder="e.g. 1 king bed" /></label>
      <label>Guests<input name="capacity" type="number" min="1" max="20" defaultValue="2" required /></label>
      <label>Floor<input name="floor" type="number" min="-10" max="250" defaultValue="1" required /></label>
      <label>Size (m²)<input name="size" type="number" min="1" max="99999999" step="0.01" required /></label>
      <label>Room photo URL (optional)<input name="roomPhoto" type="url" pattern="https://.+" maxLength={1000} placeholder="https://…" /></label>
      <label className="wide">Description<textarea name="description" rows={3} maxLength={2000} placeholder="What makes this stay special?" /></label>
    </section>
  </>;
}

export default function Catalogue() {
  const owner = useAuth().user!.sub;
  const [data, setData] = useState<CatalogueData>();
  const [selected, setSelected] = useState(0);
  const [edit, setEdit] = useState<Editor>();
  const [amount, setAmount] = useState('');
  const [nights, setNights] = useState(3);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let current = true;
    catalogue().then(result => { if (current) setData(result); })
      .catch(() => { if (current) setError('Could not load properties and rates. Check your administrator access.'); });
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
      if (latest) setData(latest);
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
  const publish = edit?.kind !== 'rate' || !edit.room.is_active;
  return <div className="studio">
    <div className="studio-top">
      <div><small>Property management</small>
        <h1>{!edit ? 'Properties & rates' : edit.kind === 'property' ? 'New property' : edit.kind === 'unit' ? 'Add accommodation' :
          publish ? 'Publish accommodation' : 'Edit nightly rate'}</h1></div>
      {edit ? <button disabled={busy} onClick={() => open()}>← Back to properties</button> :
        <button className="primary-btn" onClick={() => open({ kind: 'property' })}>+ New property</button>}
    </div>
    {notice && <p className="studio-success" role="status">{notice} <Link to={`/hotels/${selected}`}>View as guest →</Link></p>}
    {!edit ? <>
      <div className="studio-stats">{data.hotels.length} properties · {data.rooms.length - draftCount} published stays · {draftCount} drafts</div>
      <section className="studio-panel">
        <label>Choose property<select value={hotel?.id ?? ''} onChange={event => { setSelected(Number(event.target.value)); setNotice(''); }}>
          {data.hotels.map(h => <option key={h.id} value={h.id}>{h.name} · {h.city}{data.rooms.some(r => r.hotel_id === h.id && !r.is_active) ? ' · Draft' : ''}</option>)}
        </select></label>
        {hotel && <div className="studio-property"><div className="studio-photo"><PropertyImage hotel={hotel} /></div>
          <div><small>{PROPERTY_TYPE_LABEL[hotel.property_type]}</small><h2>{hotel.name}</h2>
            <p><Icon name="pin" size={16} /> {hotel.address}, {hotel.city}, {hotel.country}</p></div>
          <button onClick={() => open({ kind: 'unit', hotel })}>+ Add accommodation</button>
        </div>}
        {rooms.map(room => {
          const rate = rateFor(room);
          return <div className="studio-row" key={room.id}>
            <div><strong>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type]} {room.room_number} · {room.room_type}</strong>
              <p>{room.capacity} guests · {room.size} m² · {room.is_active ? 'Published' : 'Draft'}</p></div>
            <div>{rate ? <><strong>{money(rate.basePrice, rate.currency)}</strong> / night</> : room.is_active ? 'Test rate' : 'No rate'}</div>
            <button onClick={() => open({ kind:'rate', room })}>{!room.is_active ? 'Finish draft' : rate ? 'Edit rate' : 'Set rate'}</button>
          </div>;
        })}
        {!rooms.length && <p>Add your first accommodation to start taking bookings.</p>}
      </section>
    </> : <form className="studio-editor" onSubmit={submit}>
      <fieldset disabled={busy}>{edit.kind !== 'rate' ? <Details edit={edit} /> :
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
