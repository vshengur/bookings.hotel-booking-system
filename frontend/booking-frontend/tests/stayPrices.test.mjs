import { occupancy, shiftDate } from '../src/occupancy.ts';
import { rateTemplate, parseRateSheet } from '../src/rateSheet.ts';
import { amenityOptions, hasAmenities, amenityFields } from '../src/amenities.ts';
import test from 'node:test';
import assert from 'node:assert/strict';
import { defaultPrices, groupStays, nightlyRate, validBudget } from '../src/stayPrices.ts';

const rooms = [1, 1, 2, 3].map((hotel_id, index) => ({ id: index + 1, hotel_id }));
const prices = [200, 70.01, 110, 105].map((basePrice, index) => ({
  roomId: index + 1, basePrice, currency: index === 3 ? 'USD' : 'EUR', periods: [],
}));
prices[1].periods = [{ start: '2027-01-02', end: '2027-01-03', amount: 150.02 }];
const rates = new Map(rooms.map(room => [room.id, nightlyRate(room, prices, '2027-01-01', '2027-01-03')]));
function results(filters) {
  return groupStays(rooms, rates, { ...defaultPrices, currency: 'EUR', ...filters })
    .map(group => group.map(r => r.id));
}

test('a budget applies to all nights, includes both boundaries and excludes other currencies', () => {
  assert.deepEqual(results({ min: '220.03', max: '220.03' }), [[2]]);
  assert.deepEqual(results({ max: '219.99' }), []);
  assert.deepEqual(results({ currency: 'USD' }), [[4]]);
  assert.deepEqual(results({ currency: '' }), [[1, 2], [3], [4]]);
});

test('sort properties by their cheapest matching stay, including calendar overrides', () => {
  assert.deepEqual(results({ order: 'low' }), [[3], [2, 1]]);
  assert.deepEqual(results({ order: 'high' }), [[2, 1], [3]]);
  assert.deepEqual(results({ order: 'low', min: '221' }), [[1]]);
  assert.deepEqual(results({}), [[1, 2], [3]]);
});

test('reject negative, fractional-cent and reversed budgets', () => {
  assert.equal(validBudget(defaultPrices), true);
  assert.equal(validBudget({ ...defaultPrices, min: '0', max: '0' }), true);
  assert.equal(validBudget({ ...defaultPrices, min: '20', max: '10' }), false);
  for (const value of ['-1', '0.001', '10e2', 'x']) {
    assert.equal(validBudget({ ...defaultPrices, max: value }), false);
  }
});

test('all selected amenities and the budget must match the same room', () => {
  const choices = rooms.map((room, i) => ({ ...room, amenities:
    [ ['WiFi'], ['Terrace'], ['WiFi', 'Terrace'], [] ][i].map(name => ({ name })) }));
  const both = choices.filter(room => hasAmenities(room, ['WiFi', 'Terrace']));
  assert.deepEqual(both.map(room => room.id), [3]);
  assert.deepEqual(groupStays(both, rates, { ...defaultPrices, max: '219' }), []);
  assert.equal(hasAmenities({}, []), true);
  assert.equal(hasAmenities({}, ['WiFi']), false);
  assert.deepEqual(amenityOptions(choices, ['TV']), [['Terrace', 2], ['WiFi', 2], ['TV', 0]]);
});

test('amenity form retains existing metadata and supports clearing the list', () => {
  const data = new FormData();
  assert.deepEqual(amenityFields(data), []);
  const wifi = { name: 'WiFi', description: 'Free', amenity_type: 'basic', icon_url: 'https://example.invalid/icon' };
  data.append('amenity', JSON.stringify(wifi));
  assert.deepEqual(amenityFields(data), [wifi]);
});

test('CSV keeps quoted labels and padded numbers, skips blanks and accepts decimal commas', () => {
  const units = rooms.map(r => ({ ...r, room_number: r.id === 2 ? '=x' : '001' }));
  const hotels = new Map([[1, '=Сад; "Юг"\nA']]);
  const lines = rateTemplate(units, hotels).trimEnd().split('\r\n');
  assert.match(lines[1], /"Hotel 1 · =Сад; ""Юг"" A";"Room 001"/);
  assert.match(lines[2], /"Room =x"/);
  lines[1] += '23,45';
  lines[3] += '0.01';
  const csv = lines.join('\n');
  assert.deepEqual(parseRateSheet(csv, units, hotels), [{ roomId: 1, basePrice: 23.45 }, { roomId: 3, basePrice: 0.01 }]);
  assert.throws(() => parseRateSheet(csv + '\n' + lines[1], units, hotels), /duplicate/);
  assert.throws(() => parseRateSheet(csv, units.slice(1), hotels), /Row 2/);
  assert.throws(() => parseRateSheet(csv.replace('001', '002'), units, hotels), /Row 2/);
  assert.throws(() => parseRateSheet(rateTemplate(units, hotels), units, hotels), /at least one/);
  for (const price of ['-1', '1e2', '0', '0.001', '100000000', '=1+2', '5;5', '"']) {
    assert.throws(() => parseRateSheet(csv.replace('23,45', price), units, hotels), /Row 2/);
  }
});

test('CSV accepts comma-delimited sheets and enforces a 100 room limit', () => {
  const units = Array.from({ length: 101 }, (_, i) => ({ id: i+1, hotel_id: 1, room_number: 'A' }));
  const hotels = new Map([[1, 'Inn']]);
  const csv = rateTemplate(units, hotels).replaceAll(';', ',').replaceAll(',\r\n', ',100\r\n');
  assert.equal(parseRateSheet(csv, units, hotels).length, 100);
  assert.throws(() => parseRateSheet(csv + '101,Hotel 1 · Inn,Room A,23', units, hotels), /100/);
});

test('occupancy counts booked nights, excludes closures and releases checkout across a leap day', () => {
  const start = '2028-02-28';
  const { totals, days, rooms, available, percent } = occupancy([{ periods: [
    { start: '2028-02-26', end: '2028-03-01', status: 'booked' },
    { start: '2028-03-01', end: '2028-03-03', status: 'held' },
    { start: '2028-03-10', end: '2028-04-01', status: 'blocked' },
  ] }, { periods: [] }], start);
  assert.equal(days.at(-1), '2028-03-12');
  assert.equal(rooms[0].cells[2].status, 'held');
  assert.equal(rooms[0].cells[4].status, 'open');
  assert.deepEqual(totals, { booked: 2, held: 2, blocked: 3, open: 21 });
  assert.equal(available, 25);
  assert.equal(percent, 8);
  assert.equal(shiftDate('2027-01-01', -1), '2026-12-31');
});

test('no occupancy percentage when all nights are closed or the property is empty', () => {
  assert.equal(occupancy([], '2027-01-01').percent, null);
  const row = { periods: [{ start: '2027-01-01', end: '2027-01-15', status: 'blocked' }] };
  assert.equal(occupancy([row], '2027-01-01').percent, null);
});
