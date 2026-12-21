import { useEffect, useState } from 'react';
import { closeDates, GatewayError, reopenDates, roomCalendar, type CalendarPeriod } from '../api/gateway';
import { ACCOMMODATION_TYPE_LABEL, type Hotel, type Room } from '../types';
import './room-calendar.css';

type Props = { owner: string; room: Room; hotel: Hotel; close: () => void };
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

export default function RoomCalendar({ owner, hotel, room, close }: Props) {
  const today = iso(new Date());
  const [month, setMonth] = useState(monthOf(today));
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
          setBlock(old => next.some(p => p.status === 'blocked' && p.block_id === old?.block_id) ? old : undefined);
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
  const conflict = !invalid && periods?.some(p => p.start < end && p.end > start);
  const closures = periods?.filter((p): p is Block => p.status === 'blocked') ?? [];

  function select(first = '', until = '', selected?: Block) {
    setNotice('');
    setError('');
    setStart(first);
    setEnd(until);
    setBlock(selected);
    setPicking(false);
  }
  function choose(date: string, period?: CalendarPeriod) {
    if (period?.status === 'blocked') {
      select('', '', period);
    } else if (picking && date >= start) {
      select(start, tomorrow(date));
    } else {
      select(date, tomorrow(date));
      setPicking(true);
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

  return <div className="studio inventory">
    <div className="studio-top">
      <div><small>{hotel.name}</small><h1>Availability</h1>
        <p>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type]} {room.room_number} · {room.room_type}{!room.is_active && ' · Unpublished draft'}</p></div>
      <button disabled={busy} onClick={close}>← Back to properties</button>
    </div>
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
          <div className="month-grid">
            {['Mo','Tu','We','Th','Fr','Sa','Su'].map(d => <span key={d}>{d}</span>)}
            {Array.from({ length: days }, (_, i) => {
              const date = month.slice(0, 8) + String(i + 1).padStart(2, '0');
              const period = periods.find(p => p.start <= date && date < p.end);
              const state = date < today ? 'past' : period?.status ?? 'open';
              const selected = block ? block.block_id === (period?.status === 'blocked' && period.block_id) :
                state === 'open' && start <= date && date < end;
              const text = label(date) + ', ' + (state === 'past' ? 'Past' : statuses[state]);
              return <button key={date} className={state} style={i === 0 ? { gridColumnStart: offset + 1 } : undefined}
                disabled={date === '9999-12-31' || (state !== 'open' && state !== 'blocked')} aria-current={date === today ? 'date' : undefined}
                aria-label={text} title={text} aria-pressed={selected} onClick={() => choose(date, period)}>{i+1}</button>;
            })}
          </div>
          <div className="calendar-key">
            {Object.entries(statuses).map(([key, name]) => <span key={key}><i className={key} />{name}</span>)}
          </div>
          <p>Pick the first and last nights to close. Select a closed night to reopen its full period.</p>
        </section>
        <aside className="studio-panel studio-price" aria-live="polite">
          {block ? <>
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
        {closures.length > 0 && <section className="studio-panel closures">
          <h2>Scheduled closures</h2>
          {closures.map(p => <div key={p.block_id}>
            <span>{label(p.start)} → {label(p.end)}</span>
            <button onClick={() => { setMonth(monthOf(p.start < today ? today : p.start)); select('', '', p); window.scrollTo({ top: 0 }); }}>Review</button>
          </div>)}
        </section>}
      </div>}
  </div>;
}
