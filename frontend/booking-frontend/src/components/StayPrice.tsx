import type { nightlyRate } from '../useNightlyRate';

export default function StayPrice({ rate, nights }: { rate: ReturnType<typeof nightlyRate>; nights: number }) {
  const { amount, currency, simulated } = rate;
  const total = (Math.round(amount * 100) * nights / 100).toFixed(2);
  return <span className="stay-price">
    <strong>{total} {currency}</strong>
    <span>{nights > 1 ? `${nights} nights · ${amount.toFixed(2)} ${currency} / night` : '1 night'}
      {simulated && ' (test rate)'}</span>
  </span>;
}
