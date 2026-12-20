import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { connectInbox, getBookingNotices, markNoticeRead, type BookingNotice } from '../api/gateway';

const titles = {
  Confirmed: 'Booking confirmed',
  Cancelled: 'Booking cancelled',
  Failed: 'Booking failed',
  Expired: 'Payment deadline passed. Your room was released.',
};

const dates = new Intl.DateTimeFormat(undefined, { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
const timestamp = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

export default function BookingInbox() {
  const [items, setItems] = useState<BookingNotice[]>([]);
  const [error, setError] = useState('');
  const [loaded, setLoaded] = useState(false);
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const unread = items.filter(item => !item.readAt);

  useEffect(() => {
    const controller = new AbortController();
    let sequence = 0;
    let latest: string | undefined;
    let liveUpdate = false;
    async function refresh(live = false) {
      liveUpdate ||= live;
      const request = ++sequence;
      try {
        const list = await getBookingNotices();
        if (controller.signal.aborted || request !== sequence) return;
        setItems(list);
        setLoaded(true);
        setError('');
        if (latest !== list[0]?.id) {
          latest = list[0]?.id;
          window.dispatchEvent(new Event('booking-history-changed'));
        }
        if (liveUpdate) window.dispatchEvent(new CustomEvent('booking-notices-received', { detail: list }));
        liveUpdate = false;
      } catch {
        if (!controller.signal.aborted && request === sequence) setError('Could not refresh notifications.');
      }
    }
    const sync = () => void refresh();
    sync();
    void connectInbox(() => void refresh(true), sync, controller.signal).catch(() => { /* periodic sync remains active */ });
    const fallback = window.setInterval(sync, 60000);
    window.addEventListener('focus', sync);
    window.addEventListener('booking-inbox-refresh', sync);
    return () => {
      controller.abort();
      window.clearInterval(fallback);
      window.removeEventListener('focus', sync);
      window.removeEventListener('booking-inbox-refresh', sync);
    };
  }, []);

  useEffect(() => {
    if (!open) return;
    function outside(event: PointerEvent) {
      if (!root.current?.contains(event.target as Node)) setOpen(false);
    }
    document.addEventListener('pointerdown', outside);
    return () => document.removeEventListener('pointerdown', outside);
  }, [open]);

  async function read(item: BookingNotice) {
    if (item.readAt) return;
    try {
      await markNoticeRead(item.id);
      window.dispatchEvent(new Event('booking-inbox-refresh'));
    } catch {
      setError('Could not mark notification as read.');
    }
  }

  return <div className="inbox" ref={root} onKeyDown={event => {
    if (event.key === 'Escape') { setOpen(false); trigger.current?.focus(); }
  }} onBlur={event => { if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false); }}>
    <button type="button" ref={trigger} className="nav-btn inbox-trigger" aria-controls="booking-notices"
      aria-expanded={open} aria-label={`Notifications, ${unread.length} unread`} onClick={() => {
        if (!open) window.dispatchEvent(new Event('booking-inbox-refresh'));
        setOpen(!open);
      }}>
      <svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
        <path d="M6 9a6 6 0 0 1 12 0c0 6 3 6 3 8H3c0-2 3-2 3-8Z M10 20a2.5 2.5 0 0 0 4 0"/>
      </svg>
      {unread.length > 0 && <span className="inbox-count">{unread.length}</span>}
    </button>
    <span className="inbox-live" role="status">{unread.length > 0 && `${unread.length} unread. ${titles[unread[0].status]}`}</span>
    <section id="booking-notices" className="inbox-panel" hidden={!open} aria-label="Recent booking notifications">
      <h2>Notifications</h2>
      {items.length === 30 && <p>Showing the latest 30 updates.</p>}
      {error && <p role="alert">{error}</p>}
      {!error && !items.length && <p>{loaded ? 'No booking updates yet.' : 'Loading…'}</p>}
      {items.map(item => <article key={item.id} className={item.readAt ? 'seen' : 'unseen'}>
        <Link to={`/confirmation/${item.bookingId}`} onClick={() => { setOpen(false); void read(item); }}>
          <strong>{titles[item.status]}</strong>
          <span>{dates.formatRange(new Date(item.checkIn), new Date(item.checkOut))} · #{item.bookingId.slice(0, 8)}</span>
        </Link>
        <footer><time dateTime={item.createdAt}>{timestamp.format(new Date(item.createdAt))}</time>
          {!item.readAt && <button type="button" onClick={() => void read(item)}>Mark as read</button>}
        </footer>
      </article>)}
    </section>
  </div>;
}
