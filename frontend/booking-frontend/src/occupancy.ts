export type OccupancyRow = {
  room_id: number;
  room_number: string;
  room_type: string;
  periods: { start: string; end: string; status: 'booked' | 'blocked' | 'held' }[];
};

export const nights = 14;
export const shiftDate = (day: string, by: number) =>
  new Date(Date.parse(day) + by * 86400000).toISOString().slice(0, 10);

export function occupancy(rows: OccupancyRow[], start: string) {
  const days = Array.from({ length: nights }, (_, i) => shiftDate(start, i));
  const totals = { booked: 0, held: 0, blocked: 0, open: 0 };
  const rooms = rows.map(row => ({
    ...row,
    cells: days.map(day => {
      const period = row.periods.find(p => p.start <= day && day < p.end);
      const status = period?.status ?? 'open';
      totals[status]++;
      return { day, status, period } as const;
    }),
  }));
  const available = totals.booked + totals.open + totals.held;
  const percent = available ? Math.round(100 * totals.booked / available) : null;
  return { days, rooms, totals, available, percent };
}
