import { useEffect, useRef, useState } from 'react';
import {
  GatewayError, cancelBooking, checkGuestSession, checkRoomAvailability, createBooking, createPaymentIntent,
  getActiveRoomPrices, getBooking, getBookingHistory, getMyBookings, searchRooms, simulatePaymentSuccess,
  getBookingNotices, markNoticeRead, lookupGuest, guestProfile, guestArchive, roomOrderConsent, type BookingNotice,
} from '../api/gateway';
import { useProfile } from '../useProfile';
import { nightlyRate } from '../useNightlyRate';
import type { BookingStatus, Room } from '../types';

const sleep = (ms: number) => new Promise(resolve => setTimeout(resolve, ms));
const day = (n: number) => new Date(Date.now() + n * 86400000).toISOString().slice(0, 10);
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

async function expectError(operation: Promise<unknown>, status: number) {
  try { await operation; }
  catch (error) {
    if (error instanceof GatewayError && error.status === status) return;
    throw error;
  }
  throw new Error(`Expected HTTP ${status}, request succeeded`);
}

async function waitFor(id: string, status: BookingStatus) {
  for (let i = 0; i < 60; i++) {
    const booking = await getBooking(id);
    if (booking.status === status) return booking;
    if (['Failed', 'Expired', 'Cancelled', 'Confirmed'].includes(booking.status)) {
      throw new Error(`Expected ${status}, got ${booking.status}`);
    }
    await sleep(1000);
  }
  throw new Error(`Timeout waiting for ${status}`);
}

export default function LocalCheck() {
  const [messages, setMessages] = useState<string[]>([]);
  const [share, setShare] = useState('');
  const [started, setStarted] = useState(false);
  const delivered = useRef<BookingNotice[]>([]);
  useEffect(() => {
    const receive = (event: Event) => { delivered.current = (event as CustomEvent<BookingNotice[]>).detail; };
    window.addEventListener('booking-notices-received', receive);
    return () => window.removeEventListener('booking-notices-received', receive);
  }, []);

  async function requireNotice(bookingId: string, status: BookingNotice['status']) {
    const matches = (n: BookingNotice) => n.bookingId === bookingId && n.status === status;
    for (let i = 0; i < 40 && !delivered.current.some(matches); i++) await sleep(250);
    const stored = (await getBookingNotices()).filter(matches);
    if (stored.length !== 1 || !delivered.current.some(n => n.id === stored[0].id)) {
      throw new Error('Expected one stored and live notice for ' + status);
    }
    log('SignalR and inbox verified · ' + status);
    return stored[0];
  }
  const { state: profileState, profile } = useProfile();
  const measurement = useRef<AbortController | null>(null);
  useEffect(() => () => measurement.current?.abort(), []);
  const [owner, target] = location.hash.slice(1).split('/');
  const log = (message: string) => setMessages(lines => [...lines, new Date().toLocaleTimeString() + ' · ' + message]);

  async function measureProfile() {
    if (!profile) return;
    const controller = new AbortController();
    measurement.current = controller;
    const durations: number[] = [];
    setStarted(true);
    try {
      for (let i = 0; i < 100; i++) {
        // Keep below the shared 10 req/s per-IP Gateway limit. Exclude pacing from latency.
        if (i) await sleep(150);
        if (controller.signal.aborted) return;
        const start = performance.now();
        await guestProfile(profile.id, 'GET', AbortSignal.any([controller.signal, AbortSignal.timeout(5000)]));
        durations.push(performance.now() - start);
      }
      durations.sort((a, b) => a - b);
      const p95 = durations[94];
      log(`${p95 < 100 ? 'PASS' : 'FAIL'} · GET /api/guests/me · 100 sequential requests · p50 ${durations[49].toFixed(1)} ms · p95 ${p95.toFixed(1)} ms · target < 100 ms`);
    } catch (error) {
      if (!controller.signal.aborted) {
        const reason = error instanceof GatewayError ? 'HTTP ' + error.status : 'Timeout, session or network error';
        log(`FAIL · Profile request ${durations.length + 1}/100 · ${reason}`);
      }
    } finally {
      measurement.current = null;
      setStarted(false);
    }
  }

  async function checkExport() {
    setStarted(true);
    const controller = new AbortController();
    try {
      const id = await checkGuestSession();
      const [{ data }, history, recent, consent] = await Promise.all([
        guestArchive(id, controller.signal), getBookingHistory(id), getBookingNotices(), roomOrderConsent(id, controller.signal),
      ]);
      const ids = new Set(data.bookings.map(b => b.id));
      if (data.roomOrderConsent.revision !== consent.revision || data.roomOrderConsent.granted !== consent.granted ||
          data.consentHistory.length !== consent.revision ||
          data.profile?.id !== id || ids.size !== history.summary.totalBookings || data.bookings.length !== ids.size ||
          history.bookings.some(b => !ids.has(b.id)) || data.payments.some(p => !ids.has(p.bookingId)) ||
          recent.some(n => !data.notifications.some(item => item.id === n.id))) {
        throw new Error();
      }
      log(`PASS · Export verified · ${ids.size} bookings · ${data.payments.length} payments · ${data.notifications.length} notifications`);
    } catch {
      log('FAIL · Could not verify the export');
    } finally {
      setStarted(false);
    }
  }

  async function run(quick = false) {
    setStarted(true);
    const guestId = await checkGuestSession();
    log('Google session, guest profile and SignalR handshakes passed (Long Polling and WebSocket)');
    if (location.hash) {
      if (!uuid.test(owner) || !uuid.test(target) || owner === guestId) throw new Error('Use another guest and a valid test link.');
      await expectError(lookupGuest(owner), 403);
      log('Access to another guest profile rejected (403)');
      await expectError(getMyBookings(owner), 403);
      await expectError(getBookingHistory(owner), 403);
      await expectError(getBooking(target, true), 404);
      await expectError(createPaymentIntent(target, true), 403);
      await expectError(cancelBooking(target, 'PoC isolation check'), 404);
      if ((await getBookingNotices()).some(n => n.bookingId === target)) throw new Error('Foreign notice visible');
      log('PASS · Another guest cannot list, read, pay or cancel this booking (403, 404, 403, 404)');
      return;
    }

    const start = 45 + Math.floor(Math.random() * 220);
    const checkIn = day(start), checkOut = day(start + 2);
    const { rooms } = await searchRooms(checkIn, checkOut, 2, 0);
    if (rooms.length < (quick ? 3 : 4)) throw new Error('Not enough available rooms.');
    const rates = await getActiveRoomPrices();
    const make = (room: Room) => {
      const { amount, currency, amounts } = nightlyRate(room, rates, checkIn, checkOut);
      return { guestId, bookingId: crypto.randomUUID(), checkIn, checkOut,
        items: [{roomId: room.id, adults: 2, children: 0, nights: 2, pricePerNight: {amount, currency}, nightlyAmounts: amounts}] };
    };
    type TestBooking = ReturnType<typeof make>;
    async function availability(x: TestBooking, expected: boolean) {
      const result = await checkRoomAvailability(x.items[0].roomId, checkIn, checkOut);
      if (result.is_available !== expected) throw new Error('Unexpected availability for ' + x.bookingId);
    }
    async function reserve(x: TestBooking) {
      await createBooking(x);
      const booking = await waitFor(x.bookingId, 'AwaitingPayment');
      await availability(x, false);
      log('Hold · ' + x.bookingId);
      return booking;
    }
    async function waitForIntent(x: TestBooking, expected: string) {
      for (let i = 0; i < 30; i++) {
        try {
          if ((await createPaymentIntent(x.bookingId)).status === expected) return;
        } catch (error) {
          if (!(error instanceof GatewayError && error.status === 404)) throw error;
        }
        await sleep(1000);
      }
      throw new Error('Payment intent timeout waiting for ' + expected);
    }
    async function pay(x: TestBooking, success: boolean) {
      await waitForIntent(x, 'created');
      await simulatePaymentSuccess(x.bookingId, success ? 'success' : 'expired_card');
      await waitFor(x.bookingId, success ? 'Confirmed' : 'Failed');
      await waitForIntent(x, success ? 'succeeded' : 'failed');
      await simulatePaymentSuccess(x.bookingId, success ? 'success' : 'expired_card');
      await expectError(simulatePaymentSuccess(x.bookingId, success ? 'expired_card' : 'success'), 409);
      await availability(x, !success);
    }
    const [paid, failed, attempt, unpaid] = rooms.slice(0, 4).map(make);
    const invalid = make(rooms[0]);
    const invalidPrice = invalid.items[0].pricePerNight;
    invalidPrice.amount = invalidPrice.amount === 0.01 ? 0.02 : 0.01;
    await expectError(createBooking(invalid), 409);
    await availability(invalid, true);
    log('Price tampering rejected · ' + checkIn + ' to ' + checkOut);
    const before = await getBookingHistory(guestId);
    const begin = Date.now();
    const hold = quick ? undefined : await reserve(unpaid);
    if (!quick) {
      if (!hold?.paymentExpiresAt) throw new Error('Missing payment deadline');
      setShare(location.origin + '/poc-check#' + guestId + '/' + unpaid.bookingId);
    }
    const paidHold = await reserve(paid);
    const duration = Date.parse(paidHold.paymentExpiresAt ?? '') - Date.parse(paidHold.createdAt);
    if (!Number.isFinite(duration) || duration < 60000 || duration > 86400000 || duration % 60000) {
      throw new Error('Invalid payment window');
    }
    log('Payment window · ' + duration / 60000 + ' min');
    await pay(paid, true);
    async function checkContact() {
      const [details, intent] = await Promise.all([getBooking(paid.bookingId, true), createPaymentIntent(paid.bookingId, true)]);
      if (details.guestContact !== 'found' || intent.guestContact !== 'found') {
        throw new Error('Guest contact lookup failed in booking or payment');
      }
      const history = await getBookingHistory(guestId);
      const expected = quick ? 'Cancelled' : 'Confirmed';
      if (!history.bookings.some(b => b.id === paid.bookingId && b.status === expected) ||
          history.summary.totalBookings !== before.summary.totalBookings + 4 ||
          history.summary.confirmedBookings !== before.summary.confirmedBookings + (quick ? 0 : 1) ||
          !history.summary.totalSpent || !before.summary.totalSpent ||
          (quick && JSON.stringify(history.summary.totalSpent) !== JSON.stringify(before.summary.totalSpent)) ||
          (quick && JSON.stringify(history.summary.confirmedTotals) !== JSON.stringify(before.summary.confirmedTotals))) {
        throw new Error('Unexpected booking history or confirmed totals');
      }
      log('Guest history, spending and confirmed totals verified');
      log('Booking and payment verified the guest contact via gRPC');
    }
    const confirmation = await requireNotice(paid.bookingId, 'Confirmed');
    await markNoticeRead(confirmation.id);
    if (!(await getBookingNotices()).find(n => n.id === confirmation.id)?.readAt) throw new Error('Read receipt missing');
    const verifyPaidAt = Date.now() + duration + 60000;
    log('Payment confirmed and room unavailable');
    await reserve(failed);
    await pay(failed, false);
    await requireNotice(failed.bookingId, 'Failed');
    log('Declined payment released the room');
    const attempts = [attempt, make(rooms[2])];
    const results = await Promise.allSettled(attempts.map(createBooking));
    const winner = results.findIndex(r => r.status === 'fulfilled');
    const loser = results.find(r => r.status === 'rejected');
    if (winner < 0 || !(loser?.reason instanceof GatewayError) || loser.reason.status !== 409) {
      throw new Error('Expected one booking and one conflict');
    }
    const booked = attempts[winner];
    await waitFor(booked.bookingId, 'AwaitingPayment');
    await waitForIntent(booked, 'created');
    await cancelBooking(booked.bookingId, 'PoC concurrency check');
    await waitFor(booked.bookingId, 'Cancelled');
    await waitForIntent(booked, 'cancelled');
    await expectError(simulatePaymentSuccess(booked.bookingId), 409);
    await availability(booked, true);
    await requireNotice(booked.bookingId, 'Cancelled');
    log('One concurrent booking accepted, one rejected. Cancellation released the room');
    if (!hold?.paymentExpiresAt) {
      await cancelBooking(paid.bookingId, 'PoC refund check');
      await waitFor(paid.bookingId, 'Cancelled');
      await waitForIntent(paid, 'refunded');
      await availability(paid, true);
      log('Payment retries, conflicts and refund verified. All three rooms released');
      const race = make(rooms[0]);
      await reserve(race);
      await waitForIntent(race, 'created');
      const [payment, cancellation] = await Promise.allSettled([
        simulatePaymentSuccess(race.bookingId),
        cancelBooking(race.bookingId, 'PoC payment and cancellation race'),
      ]);
      if (cancellation.status === 'rejected') throw cancellation.reason;
      if (payment.status === 'rejected' &&
          (!(payment.reason instanceof GatewayError) || payment.reason.status !== 409)) throw payment.reason;
      const outcome = payment.status === 'fulfilled' ? 'refunded' : 'cancelled';
      await waitFor(race.bookingId, 'Cancelled');
      await waitForIntent(race, outcome);
      // Let an already dispatched test PMS confirmation arrive.
      await sleep(6000);
      await waitFor(race.bookingId, 'Cancelled');
      await waitForIntent(race, outcome);
      await availability(race, true);
      await requireNotice(race.bookingId, 'Cancelled');
      await checkContact();
      setShare(location.origin + '/poc-check#' + guestId + '/' + paid.bookingId);
      log('PASS · Concurrent payment and cancellation · ' + outcome + ' · room available');
      return;
    }
    await checkContact();
    const deadline = Date.parse(hold.paymentExpiresAt);
    if (!Number.isFinite(deadline)) throw new Error('Invalid payment deadline');
    log('Waiting for expiry · ' + new Date(deadline).toLocaleTimeString());
    while (true) {
      const { status } = await getBooking(unpaid.bookingId);
      if (status === 'Expired') break;
      if (status !== 'AwaitingPayment' || Date.now() > deadline + 120000) throw new Error('Unexpected hold status ' + status);
      if (Date.now() < deadline - 5000) await availability(unpaid, false);
      await sleep(5000);
    }
    if (Date.now() < deadline) throw new Error('Premature expiry');
    await availability(unpaid, true);
    await requireNotice(unpaid.bookingId, 'Expired');
    await waitForIntent(unpaid, 'cancelled');
    await expectError(simulatePaymentSuccess(unpaid.bookingId), 409);
    log('Expired and available after ' + Math.round((Date.now() - begin) / 1000) + ' seconds');
    await sleep(Math.max(0, verifyPaidAt - Date.now()));
    await waitFor(paid.bookingId, 'Confirmed');
    await availability(paid, false);
    log('PASS · Paid booking still confirmed and unavailable past the payment window');
  }

  return <section className="page">
    <h1>Local booking checks</h1>
    <p>{location.hash ? 'Check access from the second Google account.' :
      'Creates four test bookings. One stays confirmed. Keep this tab open until one minute after the payment window.'}</p>
    {profileState === 'loading' && <p role="status">Checking guest profile…</p>}
    {(profileState === 'missing' || profileState === 'error') &&
      <p role="alert"><a href="/profile">Open your profile</a> to complete guest details or retry.</p>}
    <button className="primary-btn" disabled={started || profileState !== 'ready'} onClick={() => {
      run().catch(e => log('FAIL · ' + (e instanceof Error ? e.message : 'Unexpected error')));
    }}>{location.hash ? 'Check isolation' : 'Start lifecycle check'}</button>
    {!location.hash && <p><button type="button" disabled={started || profileState !== 'ready'} onClick={() => {
      run(true).catch(e => log('FAIL · ' + (e instanceof Error ? e.message : 'Unexpected error')));
    }}>Quick payment check</button> Creates four test bookings, races payment against cancellation and releases all rooms. Skips the timeout.</p>}
    {!location.hash && <p><button type="button" disabled={started || profileState !== 'ready'} onClick={() => void measureProfile()}>
      Check profile latency</button> Reads your profile 100 times through the Gateway. Creates no bookings.</p>}
    {!location.hash && <p><button type="button" disabled={started || profileState !== 'ready'} onClick={() => void checkExport()}>
      Check export</button> Verifies personal data in memory without saving a file.</p>}
    {share && <p>Open this link in the second profile <code style={{overflowWrap: 'anywhere'}}>{share}</code>
      <button type="button" onClick={() => void navigator.clipboard.writeText(share)}>Copy link</button></p>}
    <ol aria-live="polite">{messages.map((line, i) => <li key={i}>{line}</li>)}</ol>
  </section>;
}
