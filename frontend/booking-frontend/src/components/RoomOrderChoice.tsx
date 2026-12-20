import { useRoomOrder } from '../useRoomOrder';

export default function RoomOrderChoice({ owner }: { owner: string }) {
  const { choice, saving, error, reload, toggle } = useRoomOrder(owner);
  return <section className="guest-download privacy-choice" aria-labelledby="room-order-title">
    <div>
      <h2 id="room-order-title">Personalised room order</h2>
      <p id="room-order-details">Use my saved room type and floor to show matching rooms first on hotel pages.
        This is optional. Prices and availability stay the same. Turning it off keeps my saved preferences.</p>
      <p role="status">{error || (saving ? 'Saving…' : !choice ? 'Checking your choice…' :
        <><strong>{choice.granted ? 'On' : 'Off'}</strong>
          {choice.changedAt && <> · Updated <time dateTime={choice.changedAt}>{new Date(choice.changedAt).toLocaleString()}</time></>}</>)}</p>
    </div>
    {error ? <button onClick={reload}>Reload choice</button> :
      <button type="button" role="switch" aria-checked={choice?.granted ?? false}
        aria-labelledby="room-order-title" aria-describedby="room-order-details"
        disabled={saving || !choice} onClick={() => void toggle()}><span /></button>}
  </section>;
}
