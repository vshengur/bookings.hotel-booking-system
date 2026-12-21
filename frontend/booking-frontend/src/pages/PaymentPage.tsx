import { useEffect, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { createPaymentIntent, simulatePaymentSuccess, getBooking, type TestPaymentScenario } from '../api/gateway';
import PaymentTimer from '../components/PaymentTimer';
import GuestContactStatus from '../components/GuestContactStatus';
import type { Booking, PaymentIntentResponse } from '../types';

async function fetchIntentWithRetry(bookingId: string, signal: AbortSignal): Promise<PaymentIntentResponse> {
  for (let attempt = 0; attempt < 30; attempt++) {
    if (signal.aborted) throw new DOMException('Aborted', 'AbortError');
    let res: Awaited<ReturnType<typeof createPaymentIntent>> | undefined;
    try {
      res = await createPaymentIntent(bookingId, true);
    } catch (err) {
      if (attempt === 29) throw err;
    }
    if (res?.status === 'created') {
      if (res.bookingId !== bookingId || !Number.isSafeInteger(res.amount) || res.amount <= 0 || !res.currency)
        throw new Error('Payment amount unavailable. Please try again later.');
      return res;
    }
    if (res?.status === 'failed') throw new Error('Payment provider could not prepare the payment.');
    if (attempt === 29) throw new Error('Payment is still being prepared. Please try again later.');
    await new Promise(r => setTimeout(r, 1000));
  }
  throw new Error('unreachable');
}

export default function PaymentPage() {
  const { bookingId } = useParams<{ bookingId: string }>();
  const navigate = useNavigate();

  const [booking, setBooking]           = useState<Booking | null>(null);
  const [intent, setIntent]             = useState<PaymentIntentResponse>();
  const [loadingIntent, setLoadingIntent] = useState(true);
  const [loadingPay, setLoadingPay]     = useState(false);
  const [error, setError]               = useState('');
  const [expired, setExpired]           = useState(false);
  const [scenario, setScenario] = useState<TestPaymentScenario>('success');
  const [paymentMessage, setPaymentMessage] = useState('');

  // Load booking (for createdAt → timer) and intent in parallel
  useEffect(() => {
    if (!bookingId) return;
    const controller = new AbortController();

    getBooking(bookingId)
      .then(result => { if (!controller.signal.aborted) setBooking(result); })
      .catch(() => { /* non-critical, timer just won't show */ });

    fetchIntentWithRetry(bookingId, controller.signal)
      .then(result => { if (!controller.signal.aborted) setIntent(result); })
      .catch(err => {
        if (!controller.signal.aborted && (err as DOMException).name !== 'AbortError')
          setError(err instanceof Error ? err.message : 'Failed to load payment intent');
      })
      .finally(() => { if (!controller.signal.aborted) setLoadingIntent(false); });

    return () => controller.abort();
  }, [bookingId]);

  async function handlePay() {
    if (!bookingId) return;
    setError('');
    setPaymentMessage('');
    setLoadingPay(true);
    try {
      await simulatePaymentSuccess(bookingId, scenario);
      for (let i = 0; i < 10; i++) {
        await new Promise(r => setTimeout(r, 1000));
        const b = await getBooking(bookingId);
        if (['Reserved', 'Confirmed', 'Failed', 'Cancelled'].includes(b.status)) {
          navigate(`/confirmation/${bookingId}`, { state: { paymentReason: scenario === 'insufficient_funds' ? 'Insufficient funds.' : scenario === 'expired_card' ? 'The card has expired.' : undefined } });
          return;
        }
      }
      navigate(`/confirmation/${bookingId}`, { state: { paymentReason: scenario === 'insufficient_funds' ? 'Insufficient funds.' : scenario === 'expired_card' ? 'The card has expired.' : undefined } });
    } catch (err: unknown) {
      setPaymentMessage(scenario === 'bank_unavailable' ? 'Could not connect to the bank. Please try again.' : err instanceof Error ? err.message : 'Payment failed');
    } finally {
      setLoadingPay(false);
    }
  }

  return (
    <div className="page">
      <h1>Payment</h1>

      {/* ── Countdown timer ── */}
      {booking?.paymentExpiresAt && (
        <PaymentTimer
          expiresAt={booking.paymentExpiresAt}
          onExpired={() => setExpired(true)}
        />
      )}

      {expired && (
        <div className="conflict-banner">
          The payment window has closed. Check My bookings for the latest status.
        </div>
      )}

      <div className="booking-summary">
        <p><strong>Booking ID:</strong> {bookingId}</p>
        <p aria-live="polite"><strong>Amount due:</strong> {intent && intent.bookingId === bookingId
          ? `${(intent.amount / 100).toFixed(2)} ${intent.currency}`
          : booking?.id === bookingId && booking ? booking.totalPrice : '—'}</p>
        {intent?.bookingId === bookingId && intent && <>
          <p><strong>Payment intent:</strong> {intent.intentId}</p>
          <GuestContactStatus status={intent.guestContact} />
        </>}
      </div>

      {loadingIntent && <p className="hint">Creating payment intent…</p>}
      {error && <p className="error">{error}</p>}
      {paymentMessage && <p className="error" role="alert">{paymentMessage}</p>}

      {!loadingIntent && !error && !expired && intent && intent.bookingId === bookingId && (
        <div className="test-card">
          <h3>Test mode</h3>
          <label>Test card scenario{' '}
            <select value={scenario} onChange={e => { setScenario(e.target.value as TestPaymentScenario); setPaymentMessage(''); }} disabled={loadingPay}>
              <option value="success">4242 4242 4242 4242 — Successful payment</option>
              <option value="insufficient_funds">4000 0000 0000 9995 — Insufficient funds</option>
              <option value="expired_card">4000 0000 0000 0069 — Expired card</option>
              <option value="bank_unavailable">4000 0000 0000 0119 — Bank connection error</option>
            </select>
          </label>
          <p>Select a test card to simulate the corresponding result.</p>
          <button className="primary-btn" onClick={handlePay} disabled={loadingPay}>
            {loadingPay ? 'Processing…' : 'Pay now (test mode)'}
          </button>
        </div>
      )}
    </div>
  );
}
