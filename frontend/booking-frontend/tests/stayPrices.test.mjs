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
