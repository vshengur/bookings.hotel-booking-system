import { useEffect, useRef, useState } from 'react';
import { changeCalendarRate, closeDates, GatewayError, reopenDates, roomCalendar, type CalendarPeriod, type ManagedRate } from '../api/gateway';
import { ACCOMMODATION_TYPE_LABEL, type Hotel, type Room } from '../types';
import './room-calendar.css';

type Props = {
  focusDay: string; owner: string; room: Room; hotel: Hotel; close: () => void;
  rate?: ManagedRate; onRate: (rate: ManagedRate) => void; reload: () => void;
};
type Block = Extract<CalendarPeriod, { status: 'blocked' }>;
const dayMs = 86400000;
const iso = (date: Date) => date.toISOString().slice(0, 10);
const tomorrow = (date: string) => iso(new Date(Date.parse(date) + dayMs));
const monthOf = (date: string) => date.slice(0, 7) + '-01';
const format = (date: string, options: Intl.DateTimeFormatOptions) =>
  new Date(date).toLocaleDateString('en-GB', { ...options, timeZone: 'UTC' });
const label = (date: string) => format(date, { day: 'numeric', month: 'short', year: 'numeric' });
const statuses = { open: 'Open', blocked: 'Closed', held: 'On hold', booked: 'Booked' };

function shiftMonth(month: string, offset: number) {
  const date = new Date(month);
  date.setUTCMonth(date.getUTCMonth() + offset);
  return iso(date);
}

export default function RoomCalendar({ focusDay, owner, hotel, room, close, rate, onRate, reload }: Props) {
  const [prices, setPrices] = useState(false);
  const [amount, setAmount] = useState('');
  const [stale, setStale] = useState(false);
  const today = iso(new Date());
  const [month, setMonth] = useState(monthOf(focusDay || today));
  const pendingDay = useRef(focusDay);
  const [periods, setPeriods] = useState<CalendarPeriod[]>();
  const [revision, setRevision] = useState(0);
  const [start, setStart] = useState('');
  const [end, setEnd] = useState('');
  const [picking, setPicking] = useState(false);
  const [block, setBlock] = useState<Block>();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');

  useEffect(() => {
    if (busy) return;
    const controller = new AbortController();
    let pending = false;
    async function refresh() {
      if (pending) return;
      pending = true;
      try {
        const next = await roomCalendar(room.id, AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]));
        if (!controller.signal.aborted) {
          setPeriods(next);
          setFailed(false);
          const first = pendingDay.current;
          if (first) {
            pendingDay.current = '';
            const entry = next.find(p => p.start <= first && first < p.end);
            if (entry?.status === 'blocked') setBlock(entry);
            if (!entry) {
              setStart(first);
              setEnd(tomorrow(first));
            }
          } else setBlock(old => next.some(p => p.status === 'blocked' && p.block_id === old?.block_id) ? old : undefined);
        }
      } catch {
        if (!controller.signal.aborted) setFailed(true);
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
  }, [room.id, revision, busy]);

  const nextMonth = month === '9999-12-01' ? '' : shiftMonth(month, 1);
  const days = nextMonth ? (Date.parse(nextMonth) - Date.parse(month)) / dayMs : 31;
  const offset = (new Date(month).getUTCDay() + 6) % 7;
  const nights = (Date.parse(end) - Date.parse(start)) / dayMs;
  const invalid = !start || !end || start < today || start.length !== 10 || end.length !== 10 || !(nights > 0);
  const conflict = !prices && !invalid && periods?.some(p => p.start < end && p.end > start);
  const closures = periods?.filter((p): p is Block => p.status === 'blocked') ?? [];
  const customRates = rate?.periods?.filter(p => p.end > today) ?? [];
  const priceAt = (day: string) => customRates.find(p => p.start <= day && day < p.end);
  const hasOverride = customRates.some(p => p.start < end && p.end > start);
  const money = (value: number) => value.toFixed(2) + ' ' + rate?.currency;

  function select(first = '', until = '', selected?: Block) {
    setNotice('');
    setError('');
    setStart(first);
    setEnd(until);
    setBlock(selected);
    setPicking(false);
  }
  function choose(date: string, period?: CalendarPeriod) {
    if (!prices && period?.status === 'blocked') {
      select('', '', period);
    } else if (picking && date >= start) {
      select(start, tomorrow(date));
    } else {
      select(date, tomorrow(date));
      if (prices) setAmount(String(priceAt(date)?.amount ?? rate?.basePrice ?? ''));
      setPicking(true);
    }
  }
  async function saveRate(value: number | null) {
    if (busy || !rate || invalid || stale) return;
    setBusy(true);
    setNotice('');
    setError('');
    try {
      onRate(await changeCalendarRate(owner, rate, start, end, value));
      select();
      setAmount('');
      setNotice(value === null ? 'Base rate restored for the selected nights.' : 'Nightly rate saved for new bookings.');
    } catch (err) {
      if (err instanceof GatewayError && err.status === 400) {
        setError('Check the dates and enter a positive price with up to two decimal places.');
      } else {
        setStale(true);
        setError(err instanceof GatewayError && err.status === 409
          ? 'The rates changed in another session. Reload before editing again.'
          : 'Could not confirm the rate change. Reload to check the current price.');
      }
    } finally {
      try { sessionStorage.removeItem('hotel_search_results'); } catch { /* optional cache */ }
      setBusy(false);
    }
  }
  async function save() {
    if (busy || !periods || failed || (!block && (invalid || conflict))) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      if (block) await reopenDates(owner, room.id, block.block_id);
      else await closeDates(owner, room.id, start, end);
      select();
      setNotice(block ? 'Dates reopened.' : 'Dates closed to new bookings.');
    } catch (err) {
      setError(err instanceof GatewayError && err.status === 409
        ? 'These nights are no longer free. Review the updated calendar.'
        : err instanceof GatewayError && err.status === 404
          ? 'This entry no longer exists. Check the updated calendar.'
          : 'Could not confirm this change. Check the calendar before retrying.');
    } finally {
      try { sessionStorage.removeItem('hotel_search_results'); } catch { /* optional cache */ }
      setPeriods(undefined);
      setBusy(false);
    }
  }

  return <div className={'studio inventory' + (prices ? ' pricing-mode' : '')}>
    <div className="studio-top">
      <div><small>{hotel.name}</small><h1>Availability & rates</h1>
        <p>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type]} {room.room_number} · {room.room_type}{!room.is_active && ' · Unpublished draft'}</p></div>
      <button disabled={busy} onClick={close}>← {focusDay ? 'Back to occupancy' : 'Back to properties'}</button>
    </div>
    <div className="calendar-mode">
      <div role="group" aria-label="Calendar mode">
        <button disabled={busy} aria-pressed={!prices} onClick={() => { select(); setPrices(false); }}>Availability</button>
        <button disabled={busy || !rate} aria-pressed={prices} onClick={() => { select(); setPrices(true); }}>Nightly rates</button>
      </div>
      {rate ? <span>Base rate <strong>{money(rate.basePrice)}</strong></span> :
        <span>Set a base rate in Properties to enable date pricing.</span>}
    </div>
    {stale && <button onClick={reload}>Reload properties and rates</button>}
    {notice && <div className="studio-success" role="status">{notice}</div>}
    {error && <div className="error" role="alert">{error}</div>}
    {failed ? <div role="alert">Could not refresh availability. <button onClick={() => setRevision(n => n+1)}>Retry</button></div> :
      !periods ? <div role="status">{busy ? 'Saving…' : 'Loading availability…'}</div> :
      <div className="studio-editor">
        <section className="studio-panel">
          <div className="month-bar">
            <button aria-label="Previous month" disabled={month <= monthOf(today)} onClick={() => setMonth(shiftMonth(month, -1))}>←</button>
            <h2 aria-live="polite">{format(month, { month: 'long', year: 'numeric' })}</h2>
            <button aria-label="Next month" disabled={!nextMonth} onClick={() => setMonth(nextMonth)}>→</button>
          </div>
          {focusDay && monthOf(focusDay) === month && <p>{label(focusDay)} · {statuses[periods.find(p => p.start <= focusDay && focusDay < p.end)?.status ?? 'open']}</p>}
          <div className="month-grid">
            {['Mo','Tu','We','Th','Fr','Sa','Su'].map(d => <span key={d}>{d}</span>)}
            {Array.from({ length: days }, (_, i) => {
              const date = month.slice(0, 8) + String(i + 1).padStart(2, '0');
              const period = periods.find(p => p.start <= date && date < p.end);
              const state = date < today ? 'past' : period?.status ?? 'open';
              const selected = block ? block.block_id === (period?.status === 'blocked' && period.block_id) :
                (prices || state === 'open') && start <= date && date < end;
              const custom = priceAt(date);
              const value = prices && rate && state !== 'past' ? custom?.amount ?? rate.basePrice : undefined;
              const text = label(date) + ', ' + (state === 'past' ? 'Past' : statuses[state]) +
                (value ? ', ' + money(value) : '');
              return <button key={date} className={state + (date === focusDay ? ' board-focus' : '') + (prices && custom ? ' special' : '')} style={i === 0 ? { gridColumnStart: offset + 1 } : undefined}
                disabled={date === '9999-12-31' || state === 'past' || (!prices && state !== 'open' && state !== 'blocked')} aria-current={date === today ? 'date' : undefined}
                aria-label={text} title={text} aria-pressed={selected} onClick={() => choose(date, period)}>{i+1}
                {value && <b>{value.toFixed(2).replace(/\.00$/, '')}</b>}</button>;
            })}
          </div>
          <div className="calendar-key">
            {Object.entries(statuses).map(([key, name]) => <span key={key}><i className={key} />{name}</span>)}
          </div>
          <p>{prices ? 'Pick the first and last nights. A gold dot marks a custom price. Existing bookings keep their original total.' :
            'Pick the first and last nights to close. Select a closed night to reopen its full period.'}</p>
        </section>
        <aside className="studio-panel studio-price" aria-live="polite">
          {prices && rate ? <form className="period-price" onSubmit={e => { e.preventDefault(); void saveRate(Number(amount)); }}>
            <small>New bookings</small><h2>Set nightly rate</h2>
            <label>First night<input type="date" min={today} max="9999-12-30" required value={start} onChange={e => {
              const day = e.target.value;
              if (day && (day.length !== 10 || day > '9999-12-30')) return;
              select(day, day ? (end > day ? end : tomorrow(day)) : '');
              if (day) setMonth(monthOf(day));
            }} /></label>
            <label>Until (exclusive)<input type="date" min={start ? tomorrow(start) : tomorrow(today)} max="9999-12-31" required value={end}
              onChange={e => select(start, e.target.value)} /></label>
            <label>Per night ({rate.currency})<input required type="number" min="0.01" step="0.01" max="99999999.99"
              placeholder={rate.basePrice.toFixed(2)} value={amount} onChange={e => setAmount(e.target.value)} /></label>
            {!invalid && <output>{nights} {nights === 1 ? 'night' : 'nights'} {Number(amount) > 0 &&
              ' · ' + money(Math.round(Number(amount) * 100) * nights / 100)}</output>}
            <button className="primary-btn" disabled={busy || stale || invalid || !amount}>{busy ? 'Saving…' : 'Save rate'}</button>
            <button type="button" disabled={busy || stale || invalid || !hasOverride} onClick={() => saveRate(null)}>Restore base rate</button>
          </form> : block ? <>
            <small>Manual closure</small><h2>Reopen dates</h2>
            <p>Remove the closure from {label(block.start)} until {label(block.end)}? The end date is excluded.</p>
            <button className="primary-btn" onClick={save}>Reopen dates</button>
          </> : <>
            <small>Manual closure</small><h2>Close dates</h2>
            <label>First closed night<input type="date" min={today} max="9999-12-30" value={start} onChange={e => {
              const day = e.target.value;
              if (day && (day.length !== 10 || day > '9999-12-30')) return;
              select(day, day ? (end > day ? end : tomorrow(day)) : '');
              if (day) setMonth(monthOf(day));
            }} /></label>
            <label>Reopen on<input type="date" min={start ? tomorrow(start) : tomorrow(today)} max="9999-12-31" value={end}
              onChange={e => select(start, e.target.value)} /></label>
            <p className={conflict ? 'error' : ''}>{invalid ? 'Choose a date range. The reopening date stays available.' :
              conflict ? 'The range includes unavailable nights.' :
              `${nights} ${nights === 1 ? 'night' : 'nights'} selected. Closure ends on ${label(end)}.`}</p>
            <button className="primary-btn" disabled={invalid || conflict} onClick={save}>Close dates</button>
          </>}
          {(block || start || end) && <button onClick={() => select()}>Clear selection</button>}
        </aside>
        {prices && customRates.length > 0 && <section className="studio-panel closures">
          <h2>Custom rates</h2>
          {customRates.map(p => <div key={p.start}>
            <span>{label(p.start)} → {label(p.end)}</span>
            <strong>{money(p.amount)} / night</strong>
            <button disabled={busy} onClick={() => { const day = p.start < today ? today : p.start;
              setMonth(monthOf(day)); select(day, p.end); setAmount(String(p.amount)); window.scrollTo({ top: 0 }); }}>Edit period</button>
          </div>)}
        </section>}
        {!prices && closures.length > 0 && <section className="studio-panel closures">
          <h2>Scheduled closures</h2>
          {closures.map(p => <div key={p.block_id}>
            <span>{label(p.start)} → {label(p.end)}</span>
            <button onClick={() => { setMonth(monthOf(p.start < today ? today : p.start)); select('', '', p); window.scrollTo({ top: 0 }); }}>Review</button>
          </div>)}
        </section>}
      </div>}
  </div>;
}
