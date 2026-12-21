import { useCallback, useEffect, useState } from 'react';
import { getActiveRoomPrices } from './api/gateway';
import { useSearch } from './useSearch';
import type { Room, RoomPrice } from './types';

import { maxStay, nightlyRate } from './stayPrices';
export { dateAt, maxStay, nightlyRate } from './stayPrices';

export function useNightlyRate() {
  const { params } = useSearch();
  const [prices, setPrices] = useState<RoomPrice[]>();
  const [error, setError] = useState(false);
  const [revision, setRevision] = useState(0);
  useEffect(() => {
    let current = true;
    getActiveRoomPrices().then(data => {
      if (current) setPrices(data);
    }).catch(() => { if (current) setError(true); });
    return () => { current = false; };
  }, [revision]);

  const nights = (Date.parse(params.checkOut) - Date.parse(params.checkIn)) / 86400000;
  const valid = nights > 0 && nights <= maxStay;
  const rate = useCallback((room: Room) => nightlyRate(room, prices, params.checkIn, params.checkOut),
    [prices, params.checkIn, params.checkOut]);
  const reload = () => { setPrices(undefined); setError(false); setRevision(n => n + 1); };
  return { rate, ready: !!prices && valid, error: error || !valid, reload };
}
