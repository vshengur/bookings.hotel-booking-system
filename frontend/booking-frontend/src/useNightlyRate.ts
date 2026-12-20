import { useEffect, useState } from 'react';
import { getActiveRoomPrices } from './api/gateway';
import type { Room, RoomPrice } from './types';

export function nightlyRate(room: Room, prices?: RoomPrice[]) {
  const price = prices?.find(p => p.roomId === room.id);
  if (price) return { amount: price.basePrice, currency: price.currency, simulated: false };
  const amount = room.accommodation_type === 'villa' ? 350 :
    room.accommodation_type === 'entire_accommodation' ? 200 : 100;
  return { amount, currency: 'EUR', simulated: true };
}

export function useNightlyRate() {
  const [prices, setPrices] = useState<RoomPrice[]>();
  const [error, setError] = useState(false);
  useEffect(() => {
    let current = true;
    getActiveRoomPrices().then(data => {
      if (current) setPrices(data);
    }).catch(() => { if (current) setError(true); });
    return () => { current = false; };
  }, []);

  const rate = (room: Room) => nightlyRate(room, prices);
  return { rate, ready: !!prices, error };
}
