import { useState } from 'react';
import { parseRateSheet, rateTemplate, type RateRow } from '../rateSheet';
import { createMissingRates, importMissingRates, GatewayError } from '../api/gateway';
import type { Hotel, Room } from '../types';

type Props = { owner: string; hotels: Hotel[]; rooms: Room[]; close: () => void; reload: (message: string) => void };
const eur = new Intl.NumberFormat('en-IE', { style: 'currency', currency: 'EUR' });

export default function MissingRates({ owner, hotels, rooms, close, reload }: Props) {
  const [property, setProperty] = useState(0);
  const [ids, setIds] = useState<number[]>([]);
  const [imported, setImported] = useState<RateRow[]>([]);
  const [sheetError, setSheetError] = useState('');
  const [price, setPrice] = useState('');
  const [nights, setNights] = useState('3');
  const [review, setReview] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const byId = new Map(hotels.map(h => [h.id, h.name]));
  const available = new Set(rooms.map(r => r.hotel_id));
  const visible = rooms.filter(r => !property || r.hotel_id === property);
  const prices = new Map(imported.map(row => [row.roomId, row.basePrice]));
  const count = imported.length || ids.length;
  const selected = rooms.filter(r => imported.length ? prices.has(r.id) : ids.includes(r.id));
  const total = Math.round(Number(price) * 100) * Number(nights);
  const valid = /^\d{1,8}([.,]\d{1,2})?$/.test(price) && Number(price) > 0 && /^[1-9]\d?$/.test(nights);
  const all = visible.length === ids.length;

  function download() {
    const csv = rateTemplate(visible, byId);
    const link = document.createElement('a');
    link.href = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    link.download = 'missing-rates.csv';
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
  }

  async function readFile(file: File) {
    setBusy(true);
    setSheetError('');
    try {
      if (file.size > 512 * 1024) throw new Error('Choose a CSV file up to 512 KB.');
      const data = await file.arrayBuffer();
      const text = new TextDecoder('utf-8', { fatal: true }).decode(data);
      setImported(parseRateSheet(text, visible, byId));
      preview(true);
    } catch (err) {
      setSheetError(err instanceof Error && !(err instanceof TypeError) ? err.message : 'Choose a UTF-8 CSV file.');
    } finally { setBusy(false); }
  }

  function preview(value: boolean) {
    if (!value) setImported([]);
    setReview(value);
    window.scrollTo({ top: 0 });
  }

  async function save() {
    if (!review || (!imported.length && !valid) || !count || busy) return;
    setBusy(true);
    try {
      if (imported.length) {
        await importMissingRates(owner, imported);
        reload(`Imported ${count} nightly ${count === 1 ? 'rate' : 'rates'}. Drafts stay unpublished.`);
        return;
      }
      await createMissingRates(owner, ids, Number(price));
      reload(`Saved ${eur.format(Number(price))} per night for ${ids.length} ${ids.length === 1 ? 'room' : 'rooms'}. Drafts stay unpublished.`);
    } catch (err) {
      setError(err instanceof GatewayError && err.status === 409
        ? 'Another rate was added. No prices were changed. Refresh the list before selecting rooms again.'
        : 'Could not confirm the rates. Refresh to check prices and property access.');
    } finally { setBusy(false); }
  }

  return <div className="studio">
    <div className="studio-top"><div><small>Base rates · EUR</small><h1>{review ? 'Review rates' : 'Missing rates'}</h1></div>
      <button disabled={busy} onClick={() => error ? reload('') : review ? preview(false) : close()}>← {review && !error ? imported.length ? 'Back to import' : 'Edit selection' : 'Back to properties'}</button>
    </div>
    {!rooms.length ? <div className="studio-panel"><h2>All caught up</h2><p>Every room in your workspace has a base rate.</p></div> :
      <div className="studio-editor">
        <section className="studio-panel">
          {review ? <><h2>Selected rooms</h2><p>Rates take effect immediately. Drafts stay unpublished.</p></> : <>
            <label>Property<select disabled={busy} value={property} onChange={e => { setSheetError(''); setProperty(Number(e.target.value)); setIds([]); }}>
              <option value={0}>All properties ({rooms.length})</option>
              {hotels.filter(h => available.has(h.id)).map(h => <option key={h.id} value={h.id}>{h.name}</option>)}
            </select></label>
            <div className="rate-select"><strong>{ids.length} of {visible.length} selected</strong>
              <button onClick={() => setIds(all || ids.length === 100 ? [] : visible.slice(0, 100).map(r => r.id))}>
                {all || ids.length === 100 ? 'Clear selection' : visible.length > 100 ? 'Select first 100' : 'Select all'}
              </button></div>
          </>}
          <div className="rate-list">{(review ? selected : visible).map(r => {
            const checked = ids.includes(r.id);
            const description = <span>{byId.get(r.hotel_id)} · {r.room_number}
              <em>{r.room_type} · {r.is_active ? 'Published' : 'Draft'}</em></span>;
            return review ? <div className="rate-line" key={r.id}>{description}<strong>{eur.format(prices.get(r.id) ?? Number(price))} / night</strong></div> :
              <label key={r.id} className="rate-line">
                <input type="checkbox" checked={checked} disabled={!checked && ids.length >= 100}
                  onChange={() => setIds(checked ? ids.filter(id => id !== r.id) : [...ids, r.id])} />{description}
              </label>;
          })}</div>
        </section>
        <aside className="studio-panel studio-price">
          {imported.length ? <>
            <h2>CSV preview</h2>
            <div className="stay-estimate">
              <small>New nightly rates</small><output>{count}</output>
              <div>Combined total · 1 night</div>
              <strong>{eur.format(imported.reduce((sum, r) => sum + Math.round(r.basePrice * 100), 0) / 100)}</strong>
            </div>
            <p>Only rooms with a price are shown. Blank prices are skipped.</p>
          </> : <>
            {review ? <h2>{eur.format(Number(price))} per night</h2> : <>
              <label>Nightly rate per room (€)<input inputMode="decimal" placeholder="120.00" value={price}
                onChange={e => setPrice(e.target.value.replace(',', '.'))} /></label>
              <label>Preview nights<input type="number" min={1} max={99} value={nights} onChange={e => setNights(e.target.value)} /></label>
              {!valid && price && <p className="error">Enter a positive price up to €99,999,999.99 and 1–99 whole nights.</p>}
            </>}
            <div className="stay-estimate" aria-live="polite"><small>Stay estimate</small>
              <div>Per room · {nights || '–'} {nights === '1' ? 'night' : 'nights'}</div>
              <output>{valid ? eur.format(total / 100) : '—'}</output>
              <div>All selected ({ids.length})</div><strong>{valid && ids.length ? eur.format(total * ids.length / 100) : '—'}</strong>
            </div>
          </>}
          <p>Only the nightly rate is saved. Existing prices and bookings stay unchanged.</p>
          {error ? <><p role="alert" className="error">{error}</p><button onClick={() => reload('')}>Refresh properties</button></> :
            <button className="primary-btn" disabled={busy || (!imported.length && !valid) || !count} onClick={() => review ? save() : preview(true)}>
              {busy ? 'Saving…' : review ? 'Confirm rates' : 'Preview rates'}
            </button>}
          {!review && <div className="rate-sheet">
            <h2>Different prices?</h2>
            <p>Fill in basePriceEUR in the UTF-8 template. Leave prices blank to skip rooms.</p>
            <button disabled={busy} onClick={download}>Download CSV · {visible.length > 100 ? 'first 100' : visible.length} rooms</button>
            <label>Preview a CSV file<input type="file" accept=".csv,text/csv" disabled={busy} onChange={e => {
              const file = e.target.files?.[0];
              e.target.value = '';
              if (file) void readFile(file);
            }} /></label>
            {sheetError && <p role="alert" className="error">{sheetError}</p>}
          </div>}
        </aside>
      </div>}
  </div>;
}
