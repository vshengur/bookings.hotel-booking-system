import { useEffect, useState } from 'react';
import { GatewayError, propertyStays, registerStay, type PropertyStay, type StayPage } from '../api/gateway';
import { shiftDate } from '../occupancy';
import type { Hotel } from '../types';
import './stay-register.css';

type Props = { owner: string; hotel: Hotel; close: () => void };
const todayUTC = () => new Date().toISOString().slice(0, 10);
const date = (day: string) => new Date(day).toLocaleDateString('en-GB',
  { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
const stamp = (utc: string) => new Date(utc).toLocaleString('en-GB',
  { dateStyle: 'medium', timeStyle: 'short', timeZone: 'UTC' }) + ' UTC';
const money = (value: number, currency: string) =>
  value.toLocaleString('en-IE', { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + ' ' + currency;
const actionFor = (stay: PropertyStay) => stay.canCheckIn ? 'check-in' : stay.canCheckOut ? 'check-out' : null;

function status(stay: PropertyStay) {
  if (stay.checkedOutAtUtc) return 'Checked out';
  if (stay.canCheckOut) return 'Departure due';
  if (stay.checkedInAtUtc) return 'In house';
  if (stay.canCheckIn) return 'Ready to arrive';
  if (stay.status === 'Confirmed' && stay.departure <= todayUTC()) return 'No arrival recorded';
  return stay.status === 'AwaitingPayment' ? 'Awaiting payment' : stay.status;
}

export default function StayRegister({ owner, hotel, close }: Props) {
  const [start, setStart] = useState(todayUTC);
  const [length, setLength] = useState(1);
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [data, setData] = useState<StayPage>();
  const [confirm, setConfirm] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const end = shiftDate(start, length);
  const latest = '9999-11-30';
  const previous = start < '0001-02-01' ? '0001-01-01' : shiftDate(start, -length);

  useEffect(() => {
    if (busy) return;
    const controller = new AbortController();
    let pending = false;
    async function refresh() {
      if (pending) return;
      pending = true;
      try {
        const result = await propertyStays(owner, hotel.id, start, end, page,
          AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]));
        if (!controller.signal.aborted) {
          setData(result);
          setError('');
          setConfirm(current => result.stays.some(s => s.id + actionFor(s) === current) ? current : '');
        }
      } catch (err) {
        if (controller.signal.aborted) return;
        setData(undefined);
        setConfirm('');
        setError(err instanceof GatewayError && [401, 403, 404].includes(err.status)
          ? 'This property is unavailable. Return to properties to refresh access.'
          : 'Could not load stays. Refresh to try again.');
      } finally { pending = false; }
    }
    void refresh();
    const timer = window.setInterval(() => { if (!document.hidden) void refresh(); }, 30000);
    window.addEventListener('focus', refresh);
    return () => {
      controller.abort();
      window.clearInterval(timer);
      window.removeEventListener('focus', refresh);
    };
  }, [owner, hotel.id, start, end, page, revision, busy]);

  function change(day = start, size = length, index = 1) {
    if (busy || day.length !== 10 || day < '0001-01-01' || day > latest) return;
    setStart(day);
    setLength(size);
    setPage(index);
    setConfirm('');
    setData(undefined);
    setError('');
    setNotice('');
    setRevision(n => n + 1);
  }

  async function save(stay: PropertyStay) {
    const operation = actionFor(stay);
    if (!operation || busy || confirm !== stay.id + operation) return;
    setBusy(true);
    setNotice('');
    try {
      await registerStay(owner, hotel.id, stay.id, operation);
      setNotice(operation === 'check-in' ? 'Arrival recorded.' : 'Departure recorded.');
    } catch (err) {
      setNotice(err instanceof GatewayError && err.status === 409
        ? 'The stay has changed or the date is outside the allowed window. Review the latest status.'
        : 'Could not confirm the change. Check the register before trying again.');
    } finally {
      setConfirm('');
      setData(undefined);
      setBusy(false);
    }
  }

  return <div className="studio register">
    <div className="studio-top">
      <div><small>{hotel.name}</small><h1>Stay register</h1></div>
      <button disabled={busy} onClick={close}>← Back to properties</button>
    </div>
    <fieldset disabled={busy} className="register-controls">
      <button aria-label="Previous period" disabled={start === '0001-01-01'} onClick={() => change(previous)}>←</button>
      <input type="date" aria-label="From date" min="0001-01-01" max={latest} value={start} onChange={e => change(e.target.value)} />
      <button aria-label="Next period" disabled={end > latest} onClick={() => change(end)}>→</button>
      <select aria-label="Period length" value={length} onChange={e => change(start, Number(e.target.value))}>
        <option value={1}>Day</option><option value={7}>7 days</option><option value={30}>30 days</option>
      </select>
      <button onClick={() => change(todayUTC(), 1)}>Today</button>
      <button onClick={() => change(start, length, page)}>Refresh</button>
    </fieldset>
    {notice && <div role="status" className="register-note">{notice}</div>}
    {error ? <p role="alert">{error}</p> : !data ? <p role="status">Loading stays…</p> : <>
      <section className="studio-panel receipts">
        <small>Payments · Scheduled arrivals</small>
        <h2>{date(start)}{length > 1 && ' – ' + date(shiftDate(end, -1))}</h2>
        {data.payments === null ? <p role="alert">Payment totals are unavailable. Refresh to try again.</p>
          : !data.payments.length ? <p>No settled payments for arrivals in this period.</p>
          : data.payments.map(p => <div className="register-totals" key={p.currency}>
            <div>Net receipts<strong>{money(p.net, p.currency)}</strong></div>
            <div>Collected<strong>{money(p.gross, p.currency)}</strong></div>
            <div>Refunded<strong>{money(p.refunded, p.currency)}</strong></div>
          </div>)}
      </section>
      <section className="studio-panel">
        <h2>Stays & departures · {data.total}</h2>
        <p>Includes departures on the first day. Only bookings entirely at this property are shown. Dates use UTC.</p>
        {!data.total && <p>No stays for these dates.</p>}
        {data.stays.map(stay => {
          const operation = actionFor(stay);
          return <article key={stay.id} className="register-row">
            <div><strong>Room {stay.rooms.join(', ')}</strong><span>#{stay.id.slice(0, 8).toUpperCase()}</span>
              <span>{stay.adults} {stay.adults === 1 ? 'adult' : 'adults'} · {stay.children} {stay.children === 1 ? 'child' : 'children'}</span></div>
            <div><strong>{date(stay.arrival)} → {date(stay.departure)}</strong>
              {stay.checkedInAtUtc && <span>Arrived {stamp(stay.checkedInAtUtc)}</span>}
              {stay.checkedOutAtUtc && <span>Departed {stamp(stay.checkedOutAtUtc)}</span>}
            </div>
            <div className="register-state"><span className={operation ? 'ready' : ''}>{status(stay)}</span>
              {operation && confirm !== stay.id + operation && <button disabled={busy} className="primary-btn"
                onClick={() => { setNotice(''); setConfirm(stay.id + operation); }}>{operation === 'check-in' ? 'Check in' : 'Check out'}</button>}
            </div>
            {operation && confirm === stay.id + operation && <div className="register-review">
              <p>{operation === 'check-in' ? 'Record the arrival? This will prevent cancellation of this booking.'
                : 'Record the departure? This action cannot be undone here.'}</p>
              <button className="primary-btn" disabled={busy} onClick={() => void save(stay)}>
                {busy ? 'Saving…' : 'Confirm ' + operation}</button>
              <button disabled={busy} onClick={() => setConfirm('')}>Go back</button>
            </div>}
          </article>;
        })}
        {(page > 1 || data.total > 25) && <div className="register-controls">
          <button disabled={busy || page <= 1} onClick={() => change(start, length, page - 1)}>Previous</button>
          Page {page}
          <button disabled={busy || page * 25 >= data.total} onClick={() => change(start, length, page + 1)}>Next</button>
        </div>}
      </section>
    </>}
  </div>;
}
