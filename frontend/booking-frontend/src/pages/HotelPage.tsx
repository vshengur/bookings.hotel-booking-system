import { useEffect, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { searchAllRooms } from '../api/gateway';
import { useSearch } from '../useSearch';
import { ACCOMMODATION_TYPE_LABEL, type Room } from '../types';

export default function HotelPage() {
  const { id } = useParams<{ id: string }>(); const navigate = useNavigate(); const { params } = useSearch();
  const [rooms, setRooms] = useState<Room[]>([]); const [error, setError] = useState('');
  useEffect(() => { const hotelId = Number(id); if (!hotelId) return; searchAllRooms(params.checkIn, params.checkOut, params.adults, params.children, hotelId).then(setRooms).catch(err => setError(err instanceof Error ? err.message : 'Failed to load hotel')); }, [id, params.adults, params.checkIn, params.checkOut, params.children]);
  const hotel = rooms[0]?.hotel;
  return <div className="page"><button className="back-btn" onClick={() => navigate(-1)}>← Back to hotels</button>{error && <p className="error">{error}</p>}{hotel && <><h1>{hotel.name}</h1><p className="hotel-name">{hotel.city}, {hotel.country} · {hotel.address}</p>{hotel.images?.length > 0 && <section className="hotel-photo-section"><h2>Hotel photos</h2><div className="hotel-photo-gallery">{hotel.images.map(image => <img key={image.id} src={image.url} alt={image.title || hotel.name} loading="lazy" />)}</div></section>}<h2>Available accommodation</h2></>}{!error && rooms.length === 0 && <p className="hint">No available accommodation for these dates.</p>}<div className="room-list">{rooms.map(room => <button key={room.id} className="room-card" onClick={() => navigate(`/rooms/${room.id}`)}>{(room.images ?? []).find(image => image.is_primary)?.url && <img src={(room.images ?? []).find(image => image.is_primary)!.url} alt={room.room_type} />}<div className="room-card-body"><h3>{ACCOMMODATION_TYPE_LABEL[room.accommodation_type]} {room.room_number} · {room.room_type}</h3><p>{room.description}</p><p>Floor {room.floor} · {room.capacity} guests · {room.bed_type} · {room.size} m²</p><span className="room-card-cta">View &amp; Book →</span></div></button>)}</div></div>;
}
