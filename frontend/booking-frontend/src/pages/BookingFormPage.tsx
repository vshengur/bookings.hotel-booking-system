import { useNightlyRate } from '../useNightlyRate';
import { useState } from 'react';
import { useNavigate, useLocation } from 'react-router-dom';
import { createBooking, GatewayError } from '../api/gateway';
import StayPrice, { NightlyBreakdown } from '../components/StayPrice';
import { getGuestId } from '../auth';
import { useSearch } from '../useSearch';
import { useProfile } from '../useProfile';
import { ACCOMMODATION_TYPE_LABEL, type Room } from '../types';

export default function BookingFormPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const { params } = useSearch();
  const { profile } = useProfile();

  const room: Room | undefined = location.state?.room;

  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  const pricing = useNightlyRate();
  if (!room) {
    return (
      <div className="page">
        <p className="error">Missing booking context. Please start from the search page.</p>
        <button onClick={() => navigate('/')}>Go to search</button>
      </div>
    );
  }

  if (pricing.error) return <p role="alert">Price unavailable. Please try again later.</p>;
  if (!pricing.ready) return <p>Loading price…</p>;
  const rate = pricing.rate(room);
  const { amount, currency, amounts } = rate;
  const checkedRoom = room; // narrowed: Room (not undefined) — TypeScript can't narrow through closures
  const nights = amounts.length;
  const total = rate.total.toFixed(2);

  async function handleConfirm(e: React.FormEvent) {
    e.preventDefault();
    setError('');
    setLoading(true);
    const bookingId = crypto.randomUUID();
    try {
      await createBooking({
        bookingId,
        guestId: getGuestId(),
        checkIn: params.checkIn,
        checkOut: params.checkOut,
        items: [{
          roomId: checkedRoom.id,
          adults: params.adults,
          children: params.children,
          nights,
          pricePerNight: { amount, currency },
          nightlyAmounts: amounts,
        }],
      });
      navigate(`/payment/${bookingId}`, { state: { total, currency } });
    } catch (err: unknown) {
      if (err instanceof GatewayError && err.status === 409 && err.message.includes('Room rate')) {
        setError('The price has changed. Review the updated total before continuing.');
        pricing.reload();
      } else setError(err instanceof Error ? err.message : 'Booking failed');
    } finally {
      setLoading(false);
    }
  }

  return (
    <div className="page">
      <button className="back-btn" onClick={() => navigate(-1)}>← Back</button>
      <h1>Confirm your booking</h1>

      <div className="booking-summary">
        {profile && <p><strong>Guest:</strong> {profile.firstName} {profile.lastName} · {profile.email}</p>}
        <p><strong>Hotel:</strong> {room.hotel?.name ?? 'Hotel'}{room.hotel?.city ? ` · ${room.hotel.city}` : ''}</p>
        <p><strong>Accommodation:</strong> {ACCOMMODATION_TYPE_LABEL[room.accommodation_type ?? 'room']} {room.room_number} · {room.room_type}</p>
        <p><strong>Check-in:</strong>  {params.checkIn}</p>
        <p><strong>Check-out:</strong> {params.checkOut}</p>
        <p><strong>Nights:</strong>    {nights}</p>
        <p><strong>Guests:</strong> {params.adults} adult{params.adults === 1 ? '' : 's'}{params.children > 0 ? `, ${params.children} child${params.children === 1 ? '' : 'ren'}` : ''}</p>
        <NightlyBreakdown rate={rate} />
        <StayPrice rate={rate} />
      </div>

      {error && <p className="error">{error}</p>}

      <form onSubmit={handleConfirm}>
        <button type="submit" className="primary-btn" disabled={loading}>
          {loading ? 'Creating booking…' : 'Proceed to payment →'}
        </button>
      </form>
    </div>
  );
}
