import { label as amenityLabel } from '../amenities';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { getRoom, checkRoomAvailability, getMyBookings } from '../api/gateway';
import { previewUrl } from '../photo';
import Icon from '../components/Icon';
import StayPrice, { NightlyBreakdown } from '../components/StayPrice';
import { useNightlyRate } from '../useNightlyRate';
import { useSearch } from '../useSearch';
import { getGuestId, isAuthenticated } from '../auth';
import { ACCOMMODATION_TYPE_LABEL, type Booking, type BookingStatus, type Room } from '../types';

const FINAL_STATUSES = new Set<BookingStatus>(['Cancelled', 'Failed', 'Expired']);

function nightsBetween(checkIn: string, checkOut: string): number {
  return Math.max(
    1,
    Math.round((new Date(checkOut).getTime() - new Date(checkIn).getTime()) / 86_400_000),
  );
}

export default function RoomDetailsPage() {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const { params } = useSearch();
  const pricing = useNightlyRate();

  const [room, setRoom]                   = useState<Room | null>(null);
  const [available, setAvailable]         = useState<boolean | null>(null);
  const [userBookings, setUserBookings]   = useState<Booking[]>([]);
  const [activeImg, setActiveImg]         = useState(0);
  const [lightbox, setLightbox]           = useState<number | null>(null);
  const [loading, setLoading]             = useState(true);
  const [error, setError]                 = useState('');

  const closeLightbox = useCallback(() => setLightbox(null), []);

  const lightboxPrev = useCallback((images: Room['images']) => {
    setLightbox(i => (i === null ? null : (i - 1 + images.length) % images.length));
  }, []);

  const lightboxNext = useCallback((images: Room['images']) => {
    setLightbox(i => (i === null ? null : (i + 1) % images.length));
  }, []);

  const viewer = useRef<HTMLDialogElement>(null);
  const viewing = lightbox !== null;
  useEffect(() => {
    const dialog = viewer.current;
    if (!viewing || !dialog) return;
    dialog.showModal();
    return () => dialog.close();
  }, [viewing]);

  useEffect(() => {
    if (!id) return;
    const roomId = Number(id);

    Promise.all([
      getRoom(roomId),
      checkRoomAvailability(roomId, params.checkIn, params.checkOut),
      isAuthenticated()
        ? getMyBookings(getGuestId()).catch(() => [] as Booking[])
        : Promise.resolve([] as Booking[]),
    ])
      .then(([r, avail, bookings]) => {
        setRoom(r);
        setAvailable(avail.is_available);
        // Show only active (non-final) bookings for this room
        setUserBookings(
          bookings.filter(b => b.roomId === roomId && !FINAL_STATUSES.has(b.status)),
        );
      })
      .catch(err => setError(err instanceof Error ? err.message : 'Failed to load room'))
      .finally(() => setLoading(false));
  }, [id, params.checkIn, params.checkOut]);

  if (loading) return <div className="page"><p className="hint">Loading…</p></div>;
  if (error)   return <div className="page"><p className="error">{error}</p></div>;
  if (!room)   return <div className="page"><p>Accommodation not found.</p></div>;

  const images   = room.images ?? [];
  const amenities = room.amenities ?? [];
  const nights   = nightsBetween(params.checkIn, params.checkOut);

  return (
    <div className="page">
      <button className="back-btn" onClick={() => navigate(-1)}>← Back</button>

      {/* ── Image gallery ── */}
      {images.length > 0 && (
        <div className="room-gallery" role="group" aria-label="Accommodation photos">
          <button className="room-hero-btn" onClick={() => setLightbox(activeImg)}>
            <img
              className="room-hero"
              src={previewUrl(images[activeImg].url, 1400)}
              alt={images[activeImg]?.title ?? room.room_type}
            />
            <span className="room-hero-zoom"><Icon name="search" size={14} /> Enlarge</span>
          </button>
          {images.length > 1 && (
            <div className="room-thumbnails">
              {images.map((img, i) => (
                <button
                  key={img.url}
                  className={`room-thumb${i === activeImg ? ' active' : ''}`}
                  onClick={() => setActiveImg(i)}
                >
                  <img src={previewUrl(img.url, 180)} alt={img.title} />
                </button>
              ))}
            </div>
          )}
        </div>
      )}

      {/* ── Lightbox ── */}
      {lightbox !== null && images.length > 0 && (
        <dialog ref={viewer} className="lightbox-overlay" aria-label="Image viewer" onCancel={closeLightbox}
          onKeyDown={event => {
            if (event.key === 'ArrowLeft') lightboxPrev(images);
            if (event.key === 'ArrowRight') lightboxNext(images);
          }}>
          {/* Transparent full-screen button — closes lightbox when clicking the backdrop */}
          <button className="lightbox-backdrop" onClick={closeLightbox} aria-label="Close lightbox" />
          <button className="lightbox-close" onClick={closeLightbox} aria-label="Close">✕</button>
          {images.length > 1 && (
            <button className="lightbox-nav lightbox-prev" aria-label="Previous image"
              onClick={() => lightboxPrev(images)}>‹</button>
          )}
          <figure className="lightbox-content">
            <img src={images[lightbox]?.url} alt={images[lightbox]?.title ?? ''} />
            {images[lightbox]?.title && (
              <figcaption className="lightbox-caption">{images[lightbox].title}</figcaption>
            )}
          </figure>
          {images.length > 1 && (
            <button className="lightbox-nav lightbox-next" aria-label="Next image"
              onClick={() => lightboxNext(images)}>›</button>
          )}
        </dialog>
      )}

      <p className="hotel-name">{room.hotel?.name ?? 'Hotel'} · {room.hotel?.city}{room.hotel?.address ? ` · ${room.hotel.address}` : ''}</p>
      <h1>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type ?? 'room']} {room.room_number} · {room.room_type}</h1>
      <p className="room-meta">
        Floor {room.floor} · {room.capacity} guests · {room.bed_type} · {room.size} m²
      </p>
      <p>{room.description}</p>

      {amenities.length > 0 && (
        <>
          <h3>Amenities</h3>
          <ul className="amenity-list">
            {amenities.map(a => <li key={`${a.amenity_type}-${a.name}`} title={a.description}>{amenityLabel(a.name)}</li>)}
          </ul>
        </>
      )}

      {/* ── Existing user bookings for this room ── */}
      {userBookings.length > 0 && (
        <div className="room-existing-bookings">
          <h3>Your active bookings for this accommodation</h3>
          {userBookings.map(b => (
            <div key={b.id} className="room-booking-item">
              <span>{b.checkIn} → {b.checkOut}</span>
              <span className={`booking-status ${b.status === 'Confirmed' || b.status === 'Reserved' ? 'status-ok' : ''}`}>
                {b.status}
              </span>
              <button className="room-link" onClick={() => navigate(`/confirmation/${b.id}`)}>
                View →
              </button>
            </div>
          ))}
        </div>
      )}

      {/* ── Dates + Book button ── */}
      <div className="booking-summary">
        {pricing.ready ? <><StayPrice rate={pricing.rate(room)} /><NightlyBreakdown rate={pricing.rate(room)} /></> :
          <p role="status">{pricing.error ? 'Price unavailable. Please try again later.' : 'Loading price…'}</p>}
        <p>
          <strong>{params.checkIn}</strong> → <strong>{params.checkOut}</strong>
          &nbsp;({nights} night{nights === 1 ? '' : 's'})
          &nbsp;· {params.adults} adult{params.adults === 1 ? '' : 's'}
          {params.children > 0 && `, ${params.children} child${params.children === 1 ? '' : 'ren'}`}
        </p>
        {available === false && (
          <p className="error">This accommodation is not available for the selected dates.</p>
        )}
      </div>

      <button
        className="primary-btn"
        disabled={!available || !pricing.ready}
        onClick={() => navigate('/booking', { state: { room } })}
      >
        {available === false ? 'Not available' : 'Book this accommodation'}
      </button>
    </div>
  );
}
