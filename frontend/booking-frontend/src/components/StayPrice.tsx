import { dateAt, type nightlyRate } from '../useNightlyRate';

type Rate = ReturnType<typeof nightlyRate>;
const nightLabel = new Intl.DateTimeFormat('en-GB',
  { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC', year: 'numeric' });

export default function StayPrice({ rate }: { rate: Rate }) {
  const { amount, amounts, total, currency, simulated, varies } = rate;
  return <span className="stay-price">
    <strong>{total.toFixed(2)} {currency}</strong>
    <span>{amounts.length > 1 ? `${amounts.length} nights · ${varies ? 'Rates vary by date' : amount.toFixed(2) + ' ' + currency + ' / night'}` : '1 night'}
      {simulated && ' (test rate)'}</span>
  </span>;
}

export function NightlyBreakdown({ rate }: { rate: Rate }) {
  const { start, amounts, currency } = rate;
  if (amounts.length <= 1) return null;
  return <details className="nightly-breakdown" open={rate.varies && amounts.length <= 7}>
    <summary>Price by night</summary>
    <dl>{amounts.map((amount, i) => {
      const day = dateAt(start, i);
      return <div key={day}><dt><time dateTime={day}>{nightLabel.format(new Date(day))}</time></dt>
        <dd>{amount.toFixed(2)} {currency}</dd></div>;
    })}</dl>
  </details>;
}
