import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { getBookingHistory, type BookingHistory as HistoryData, type CurrencyTotal } from '../api/gateway';
import { getGuestId } from '../auth';
import type { BookingStatus } from '../types';

const STATUS_LABEL: Record<BookingStatus, string> = {
  Created:        'Processing…',
  Pending:        'Processing…',
  AwaitingPayment:'Awaiting payment',
  Reserved:       'Reserved',
  Confirmed:      'Confirmed',
  Cancelled:      'Cancelled',
  Failed:         'Payment failed',
  Expired:        'Expired',
};

const STATUS_CLASS: Record<BookingStatus, string> = {
  Created:        '',
  Pending:        '',
  AwaitingPayment:'',
  Reserved:       'status-ok',
  Confirmed:      'status-ok',
  Cancelled:      'status-bad',
  Failed:         'status-bad',
  Expired:        'status-bad',
};

function Totals({ values }: { values?: CurrencyTotal[] | null }) {
  if (!values) return <dd>Unavailable</dd>;
  return (
    <dd>{values.length ? values.map(({ currency, amount }) =>
      <span key={currency}>{amount.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })} {currency}</span>
    ) : '0'}</dd>
  );
}

export default function BookingHistory() {
  const [page, setPage] = useState(1);
  const [history, setHistory] = useState<HistoryData>();
  const summary = history?.summary;
  const bookings = history?.bookings ?? [];
  const pages = history ? Math.ceil(history.summary.totalBookings / history.pageSize) : 0;

  function changePage(next: number) {
    setPage(next);
    setLoading(true);
    setError('');
  }
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');

  useEffect(() => {
    const guestId = getGuestId();
    let sequence = 0;
    async function refresh() {
      const request = ++sequence;
      try {
        const result = await getBookingHistory(guestId, page);
        if (request !== sequence) return;
        if (page > 1 && !result.bookings.length) {
          setPage(Math.max(1, Math.ceil(result.summary.totalBookings / result.pageSize)));
          return;
        }
        setHistory(result);
        setError('');
      } catch (err) {
        if (request === sequence) setError(err instanceof Error ? err.message : 'Failed to load bookings');
      } finally {
        if (request === sequence) setLoading(false);
      }
    }
    void refresh();
    window.addEventListener('booking-history-changed', refresh);
    return () => { sequence++; window.removeEventListener('booking-history-changed', refresh); };
  }, [page]);

  return (
    <section aria-label="Booking history" aria-busy={loading}>
      {summary && (
        <>
          <dl className="history-summary">
            <div><dt>All bookings</dt><dd>{summary.totalBookings}</dd></div>
            <div><dt>Confirmed</dt><dd>{summary.confirmedBookings}</dd></div>
            <div><dt>Past stays</dt><dd>{summary.pastStays}</dd></div>
            <div><dt>Confirmed value</dt><Totals values={summary.confirmedTotals} /></div>
            <div><dt>Total spent</dt><Totals values={summary.totalSpent} /></div>
          </dl>
          <p className="hint">Past stays use the scheduled check-out date (UTC). Confirmed value includes upcoming stays. Total spent counts successful payments and excludes refunds.</p>
        </>
      )}
      {pages > 1 && (
        <nav className="history-pages" aria-label="Booking pages">
          <button disabled={loading || page === 1} onClick={() => changePage(page - 1)}>Previous</button>
          <span aria-live="polite">Page {page} of {pages}</span>
          <button disabled={loading || page >= pages} onClick={() => changePage(page + 1)}>Next</button>
        </nav>
      )}

      {loading && <p className="hint">Loading…</p>}
      {error && <p className="error" role="alert">{error}</p>}

      {!loading && !error && bookings.length === 0 && (
        <p className="hint">
          No bookings yet.{' '}
          <Link to="/">Search rooms →</Link>
        </p>
      )}

      {!loading && !error && <div className="booking-list">
        {bookings.map(b => (
          <article key={b.id} className="booking-card">
            <Link className="booking-card-link" to={`/confirmation/${b.id}`} aria-label={`View booking ${b.id}`} />
            <div className="booking-card-body">
              <div className="booking-card-dates">
                <span>{b.checkIn}</span>
                <span className="arrow">→</span>
                <span>{b.checkOut}</span>
              </div>
              <div className="booking-card-meta">
                <p className="booking-card-total">{b.totalPrice}</p>
                {!!b.roomId && (
                  <Link className="room-link booking-room-link" to={`/rooms/${b.roomId}`}>
                    Room {b.roomId} →
                  </Link>
                )}
              </div>
            </div>
            <span className={`booking-status ${STATUS_CLASS[b.status] ?? ''}`}>
              {STATUS_LABEL[b.status] ?? b.status}
            </span>
          </article>
        ))}
      </div>}
    </section>
  );
}
