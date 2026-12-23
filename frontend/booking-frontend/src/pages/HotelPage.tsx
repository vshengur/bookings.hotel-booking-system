import { useContext, useEffect, useState } from 'react';
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom';
import { useAuth } from '../useAuth';
import { ProfileContext } from '../useProfile';
import { useRoomOrder } from '../useRoomOrder';
import { searchAllRooms } from '../api/gateway';
import { useSearch } from '../useSearch';
import { useNightlyRate } from '../useNightlyRate';
import { ACCOMMODATION_TYPE_LABEL, type Room } from '../types';
import { previewUrl } from '../photo';
import Icon from '../components/Icon';
import { hasAmenities, label } from '../amenities';
import { defaultPrices, withinBudget, type PriceFilter } from '../stayPrices';
import StayPrice from '../components/StayPrice';

export default function HotelPage() {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const { params } = useSearch();
  const [rooms, setRooms] = useState<Room[]>();
  const [error, setError] = useState('');
  const pricing = useNightlyRate();
  const { user } = useAuth();
  const profile = useContext(ProfileContext)?.profile;
  const { choice } = useRoomOrder(user?.sub);
  const preferences = choice?.granted && profile && profile.id === user?.sub ? profile.preferences : undefined;
  const preferredType = preferences?.roomType.toLowerCase();
  const floorDirection = preferences?.floor === 'high' ? -1 : preferences?.floor === 'low' ? 1 : 0;
  const personalised = Boolean(preferredType || floorDirection);
  const { state } = useLocation();
  const [showAll, setShowAll] = useState(false);
  const prices: PriceFilter = state?.prices ?? defaultPrices;
  const amenities: string[] = showAll ? [] : state?.amenities ?? [];
  const hasBudget = !showAll && !!(prices.min || prices.max || prices.currency);
  const filtered = hasBudget && pricing.ready;
  const matching = rooms?.filter(room => {
    if (!hasAmenities(room, amenities)) return false;
    if (!filtered) return true;
    const rate = pricing.rate(room);
    return withinBudget(rate.total, rate.currency, prices);
  });
  const ordered = personalised ? matching?.slice().sort((a, b) =>
    Number(b.room_type.toLowerCase() === preferredType) - Number(a.room_type.toLowerCase() === preferredType)
    || floorDirection * (a.floor - b.floor)) : matching;

  useEffect(() => {
    let current = true;
    const hotelId = Number(id);
    if (!hotelId) return;
    searchAllRooms(params.checkIn, params.checkOut, params.adults, params.children, hotelId)
      .then(result => { if (current) setRooms(result); })
      .catch(err => { if (current) setError(err instanceof Error ? err.message : 'Failed to load hotel'); });
    return () => { current = false; };
  }, [id, params.adults, params.checkIn, params.checkOut, params.children]);

  const hotel = rooms?.[0]?.hotel;
  return <div className="page">
    <button className="back-btn" onClick={() => navigate(-1)}>← Back to hotels</button>
    {error || !Number(id) ? <p className="error">{error || 'Invalid hotel'}</p> :
      !rooms ? <p role="status" className="hint">Checking availability…</p> :
        !rooms.length && <p className="hint">No available accommodation for these dates.</p>}
    {hotel && <>
      <h1>{hotel.name}</h1>
      <p className="hotel-name"><Icon name="pin" size={17} /> {hotel.city}, {hotel.country} · {hotel.address}</p>
      {hotel.images?.length > 0 && <div className="hotel-photo-gallery" aria-label="Hotel photos">
        {hotel.images.map(image => <img key={image.id} src={previewUrl(image.url, 1400)} alt={image.title || hotel.name} />)}
      </div>}
      <h2>Available accommodation</h2>
      {hasBudget && !pricing.ready && (pricing.error
        ? <p role="alert">Prices unavailable. Budget filter paused. <button onClick={pricing.reload}>Retry prices</button></p>
        : <p role="status">Checking your budget…</p>)}
      {(filtered || amenities.length > 0) && (rooms?.length !== matching?.length || amenities.length > 0) &&
        <div className="price-summary">
        <span>{matching?.length ? 'Matching rooms' : 'No rooms match your filters'}
          {filtered && <> · {prices.min || '0'} – {prices.max || 'Any'} {prices.currency}</>}
          {amenities.length > 0 && <> · {amenities.map(label).join(' · ')}</>}</span>
        <button onClick={() => setShowAll(true)}>Show all rooms</button>
      </div>}
      {personalised && <p className="room-order-note">Sorted by your room preferences. <Link to="/profile">Manage in profile</Link></p>}
      <p className="hint">{params.checkIn} → {params.checkOut} · {params.adults + params.children} guest{params.adults + params.children === 1 ? '' : 's'}</p>
    </>}
    <div className="room-list">
      {(!hasBudget || pricing.ready || pricing.error) && ordered?.map(room => {
        const photo = room.images?.find(image => image.is_primary) ?? room.images?.[0];
        const price = pricing.ready ? pricing.rate(room) : null;
        return <button key={room.id} className="room-card" onClick={() => navigate(`/rooms/${room.id}`)}>
          {photo && <img src={previewUrl(photo.url, 550)} alt={room.room_type} loading="lazy" />}
          <div className="room-card-body">
            <h3>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type]} {room.room_number} · {room.room_type}</h3>
            {room.description && <p>{room.description}</p>}
            {!!room.amenities?.length && <div className="amenity-highlights">
              {room.amenities.slice(0, 3).map(item => <span key={item.name}>{label(item.name)}</span>)}
              {room.amenities.length > 3 && <span>+{room.amenities.length - 3}</span>}
            </div>}
            <p><Icon name="guests" size={16} /> {room.capacity} {room.capacity === 1 ? 'guest' : 'guests'} · {room.size} m² · Floor {room.floor}{room.bed_type && ' · ' + room.bed_type}</p>
          </div>
          <div className="room-card-rate">
            {price ? <StayPrice rate={price} /> : pricing.error ? 'Price unavailable' : 'Loading price…'}
            <span className="room-card-cta">View &amp; book <Icon name="arrow" size={16} /></span>
          </div>
        </button>;
      })}
    </div>
  </div>;
}
