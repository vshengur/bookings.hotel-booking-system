import { useEffect, useState } from 'react';
import { propertyOccupancy, GatewayError } from '../api/gateway';
import { nights, occupancy, shiftDate, type OccupancyRow } from '../occupancy';
import type { Hotel } from '../types';
import './occupancy.css';

type Props = {
  owner: string; hotel: Hotel; start: string; change: (date: string) => void;
  close: () => void; inspect: (id: number, day: string) => void;
};

const names = { open: 'Open', held: 'On hold', booked: 'Booked', blocked: 'Closed' };
const symbols = { open: '·', held: 'H', booked: 'B', blocked: '×' };
const todayUTC = () => new Date().toISOString().slice(0, 10);
const format = (day: string, options: Intl.DateTimeFormatOptions = { day: 'numeric', month: 'short', year: 'numeric' }) =>
  new Date(day).toLocaleDateString('en-GB', { ...options, timeZone: 'UTC' });

export default function OccupancyBoard({ owner, hotel, start, change, close, inspect }: Props) {
  const [snapshot, setSnapshot] = useState<{ rows: OccupancyRow[]; time: Date }>();
  const [failure, setFailure] = useState('');
  const [revision, setRevision] = useState(0);
  const today = todayUTC();
  const end = shiftDate(start, nights);
  const latest = '9999-12-17';

  useEffect(() => {
    const controller = new AbortController();
    let pending = false;
    async function refresh() {
      if (pending) return;
      const now = todayUTC();
      if (start < now) { change(now); return; }
      pending = true;
      try {
        const rows = await propertyOccupancy(owner, hotel.id, start, end,
          AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]));
        if (!controller.signal.aborted) {
          setFailure('');
          setSnapshot({ rows, time: new Date() });
        }
      } catch (error) {
        if (controller.signal.aborted) return;
        setSnapshot(undefined);
        setFailure(error instanceof GatewayError && [401, 403, 404].includes(error.status)
          ? 'Access to this property has changed. Return to properties to refresh your access.'
          : 'Could not load availability. Refresh to try again.');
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
  }, [owner, hotel.id, start, end, revision, change]);

  const { days, rooms, totals, available, percent } = occupancy(snapshot?.rows ?? [], start);
  const previous = shiftDate(start, -nights);
  const next = end > latest ? latest : end;
  return <div className="studio inventory board">
    <div className="studio-top">
      <div><small>{hotel.name}</small><h1>Room occupancy</h1></div>
      <button onClick={close}>← Back to properties</button>
    </div>
    <div className="board-controls">
      <button aria-label="Previous 14 nights" disabled={start <= today} onClick={() => change(previous < today ? today : previous)}>←</button>
      <input type="date" aria-label="First night" min={today} max={latest} value={start} onChange={e => {
        const day = e.target.value;
        if (day.length === 10 && day >= today && day <= latest) change(day);
      }} />
      <button aria-label="Next 14 nights" disabled={start >= latest} onClick={() => change(next)}>→</button>
      <button disabled={start === today} onClick={() => change(today)}>Today</button>
      <button onClick={() => setRevision(n => n + 1)}>Refresh</button>
      {snapshot && <span>Updated {snapshot.time.toLocaleTimeString('en-GB')}</span>}
    </div>
    {failure ? <div role="alert">{failure}</div> : !snapshot ? <div role="status">Loading occupancy…</div> :
      !rooms.length ? <section className="studio-panel"><h2>No published rooms</h2><p>Publish a room to see its availability here.</p></section> : <>
        <section className="board-summary" aria-label="Occupancy summary">
          <div><span>Occupancy</span><strong>{percent === null ? '—' : percent + '%'}</strong>
            <span>{totals.booked} of {available} room nights booked</span></div>
          {(['open', 'held', 'blocked'] as const).map(key => <div key={key}><span>{names[key]}</span>
            <strong>{totals[key]}</strong><span>Room nights</span></div>)}
        </section>
        <section className="studio-panel">
          <h2>{format(start)} – {format(days[nights - 1])}</h2>
          <p>14 nights · Published rooms only. Closed nights are excluded from occupancy.</p>
          <div className="board-key">{(Object.keys(names) as (keyof typeof names)[]).map(key =>
            <span key={key}><b className={key}>{symbols[key]}</b>{names[key]}</span>)}</div>
          <div className="board-scroll" role="region" aria-label="Nightly availability" tabIndex={0}>
            <table aria-label="Room occupancy by night">
              <thead><tr><th scope="col">Room</th>{days.map(day => <th key={day} scope="col" aria-current={day === today ? 'date' : undefined}>
                <span>{format(day, { weekday: 'short' })}</span>{day.slice(-2)}
              </th>)}</tr></thead>
              <tbody>{rooms.map(room => <tr key={room.room_id}>
                <th scope="row">{room.room_number}<span>{room.room_type}</span></th>
                {room.cells.map(({ day, status, period }) => {
                  const label = room.room_number + ' · ' + format(day) + ' · ' + names[status] +
                    (period ? ' (' + format(period.start) + ' until ' + format(period.end) + ')' : '');
                  return <td key={day}><button className={status} title={label} aria-label={label + ' · Open calendar'}
                    onClick={() => inspect(room.room_id, day)}>{symbols[status]}</button></td>;
                })}
              </tr>)}</tbody>
            </table>
          </div>
          <p>Select a night to view the room calendar, close dates or edit rates. Checkout nights are free for new arrivals.</p>
        </section>
      </>}
  </div>;
}
