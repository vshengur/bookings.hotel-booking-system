import { useEffect, useState } from 'react';
import { getActiveRoomPrices } from './api/gateway';
import { useSearch } from './useSearch';
import type { Room, RoomPrice } from './types';

export const maxStay = 3660;
export const dateAt = (start: string, offset: number) =>
  new Date(Date.parse(start) + offset * 86400000).toISOString().slice(0, 10);

export function nightlyRate(room: Room, prices: RoomPrice[] | undefined, start: string, end: string) {
  const price = prices?.find(p => p.roomId === room.id);
  const base = price?.basePrice ?? (room.accommodation_type === 'villa' ? 350 :
    room.accommodation_type === 'entire_accommodation' ? 200 : 100);
  const nights = (Date.parse(end) - Date.parse(start)) / 86400000;
  const amounts = Array<number>(Number.isInteger(nights) && nights > 0 && nights <= maxStay ? nights : 0).fill(base);
  for (const period of price?.periods ?? []) {
    if (period.start >= end || period.end <= start) continue;
    const from = Math.max(0, (Date.parse(period.start) - Date.parse(start)) / 86400000);
    const until = (Date.parse(period.end) - Date.parse(start)) / 86400000;
    amounts.fill(period.amount, from, until);
  }
  const cents = amounts.reduce((sum, amount) => sum + Math.round(amount * 100), 0);
  return { start, amounts, amount: amounts[0] ?? base, currency: price?.currency ?? 'EUR',
    simulated: !price, total: cents / 100, varies: amounts.some(a => a !== amounts[0]) };
}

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
  const rate = (room: Room) => nightlyRate(room, prices, params.checkIn, params.checkOut);
  const reload = () => { setPrices(undefined); setError(false); setRevision(n => n + 1); };
  return { rate, ready: !!prices && valid, error: error || !valid, reload };
}
