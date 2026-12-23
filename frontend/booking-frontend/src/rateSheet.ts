import type { Room } from './types';

type Unit = Pick<Room, 'id' | 'room_number' | 'hotel_id'>;
export type RateRow = { roomId: number; basePrice: number };
const columns = ['roomId', 'property', 'room', 'basePriceEUR'];
const clean = (text: string) => text.replace(/[\r\n]+/g, ' ');

// Текстовые столбцы начинаются с фиксированного слова, чтобы редактор не выполнял формулы
// из названий отелей и не преобразовывал номера вроде 001 или 1-2 в числа и даты.
function labels(room: Unit, hotels: Map<number, string>) {
  return [String(room.id), 'Hotel ' + room.hotel_id + ' · ' + clean(hotels.get(room.hotel_id) ?? ''), 'Room ' + clean(room.room_number)];
}

export function rateTemplate(rooms: Unit[], hotels: Map<number, string>) {
  const rows = rooms.slice(0, 100).map(room => labels(room, hotels)
    .map(value => '"' + value.replaceAll('"', '""') + '"').join(';') + ';');
  return '\uFEFF' + [columns.join(';'), ...rows].join('\r\n') + '\r\n';
}

function fields(line: string, separator: string, row: number) {
  const result: string[] = [];
  let index = 0;
  while (index <= line.length) {
    let value = '';
    if (line[index] === '"') {
      index++;
      for (;;) {
        if (index >= line.length) throw new Error(`Row ${row}: unclosed quotation mark.`);
        if (line[index] === '"') {
          index++;
          if (line[index] !== '"') break;
        }
        value += line[index++];
      }
    } else {
      while (index < line.length && line[index] !== separator && line[index] !== '"') value += line[index++];
    }
    if (index < line.length && line[index] !== separator) throw new Error(`Row ${row}: invalid CSV quoting.`);
    result.push(value);
    index++;
    if (result.length > columns.length) break;
  }
  return result;
}

export function parseRateSheet(text: string, rooms: Unit[], hotels: Map<number, string>): RateRow[] {
  const [header, ...lines] = text.replace(/^\uFEFF/, '').split(/\r\n|\n|\r/);
  const separator = header.includes(';') ? ';' : ',';
  if (fields(header, separator, 1).join('|') !== columns.join('|')) throw new Error('Use the CSV template with its original header.');
  const available = new Map(rooms.map(room => [room.id, labels(room, hotels)]));
  const seen = new Set<number>();
  const rates: RateRow[] = [];
  for (const [i, line] of lines.entries()) {
    if (!line.trim()) continue;
    const row = i + 2;
    const cells = fields(line, separator, row);
    if (cells.length !== columns.length) throw new Error(`Row ${row}: expected four columns.`);
    const roomId = Number(cells[0]);
    const expected = available.get(roomId);
    if (!expected || expected.some((value, j) => value !== cells[j]))
      throw new Error(`Row ${row}: room does not match the current list. Download a new template.`);
    if (seen.has(roomId)) throw new Error(`Row ${row}: duplicate room.`);
    seen.add(roomId);
    if (seen.size > 100) throw new Error('Import at most 100 rooms at a time.');
    const price = cells[3].trim().replace(',', '.');
    if (!price) continue;
    if (!/^\d{1,8}(\.\d{1,2})?$/.test(price) || Number(price) <= 0)
      throw new Error(`Row ${row}: enter a nightly price from €0.01 to €99,999,999.99.`);
    rates.push({ roomId, basePrice: Number(price) });
  }
  if (!rates.length) throw new Error('Fill in basePriceEUR for at least one room.');
  return rates;
}
