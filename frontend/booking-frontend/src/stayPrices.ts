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

export type PriceFilter = { min: string; max: string; order: 'default' | 'low' | 'high'; currency: string };
export const defaultPrices: PriceFilter = { min: '', max: '', order: 'default', currency: '' };

export function validBudget(filter: PriceFilter) {
  const valid = (value: string) => !value || /^\d{1,12}(\.\d{0,2})?$/.test(value);
  return valid(filter.min) && valid(filter.max) && (!filter.max || Number(filter.min) <= Number(filter.max));
}

export function withinBudget(total: number, currency: string, filter: PriceFilter) {
  return (!filter.currency || currency === filter.currency) &&
    (!filter.min || total >= Number(filter.min)) && (!filter.max || total <= Number(filter.max));
}

export function groupStays(rooms: Room[], rates: Map<number, ReturnType<typeof nightlyRate>>, filter: PriceFilter) {
  const groups = new Map<number, Room[]>();
  for (const room of rooms) {
    const rate = rates.get(room.id);
    if (rate && !withinBudget(rate.total, rate.currency, filter)) continue;
    const key = room.hotel_id;
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key)!.push(room);
  }
  const result = Array.from(groups.values());
  if (filter.order !== 'default' && rates.size) {
    const compare = (a: Room, b: Room) => rates.get(a.id)!.total - rates.get(b.id)!.total;
    for (const rooms of result) rooms.sort(compare);
    // Цена на карточке объекта — минимальная сумма среди подходящих номеров.
    const direction = filter.order === 'low' ? 1 : -1;
    result.sort((a, b) => direction * compare(a[0], b[0]));
  }
  return result;
}
