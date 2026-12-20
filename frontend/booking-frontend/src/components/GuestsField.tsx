import { useEffect, useRef, useState } from 'react';
import Icon from './Icon';

type Props = {
  adults: number;
  children: number;
  change: (field: 'adults' | 'children', count: number) => void;
};

export default function GuestsField({ adults, children, change }: Props) {
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (!open) return;
    function closeOutside(e: PointerEvent) {
      if (!box.current?.contains(e.target as Node)) setOpen(false);
    }
    document.addEventListener('pointerdown', closeOutside);
    return () => document.removeEventListener('pointerdown', closeOutside);
  }, [open]);

  function close() {
    setOpen(false);
    trigger.current?.focus();
  }

  const total = adults + children;
  return <div className="guest-field" ref={box} onBlur={e => {
    if (e.relatedTarget && !e.currentTarget.contains(e.relatedTarget)) setOpen(false);
  }} onKeyDown={e => { if (open && e.key === 'Escape') close(); }}>
    <button className="guest-trigger" type="button" ref={trigger} aria-expanded={open}
      aria-controls={open ? 'guest-counts' : undefined} onClick={() => setOpen(!open)}>
      <span className="field-caption"><Icon name="guests" size={16} />Guests</span>
      <span className="guest-value">{total} {total === 1 ? 'guest' : 'guests'} <Icon name="down" size={14} /></span>
    </button>
    {open && <div id="guest-counts" className="guest-popover" role="group" aria-label="Guest counts">
      {(['adults', 'children'] as const).map(field => {
        const count = field === 'adults' ? adults : children;
        return <div key={field} className="count-row">
          <span>{field === 'adults' ? 'Adults' : 'Children'}</span>
          <button type="button" aria-label={'Decrease ' + field} disabled={count <= (field === 'adults' ? 1 : 0)}
            onClick={() => change(field, count - 1)}>−</button>
          <output aria-label={field}>{count}</output>
          <button type="button" aria-label={'Increase ' + field} disabled={count >= 10}
            onClick={() => change(field, count + 1)}>+</button>
        </div>;
      })}
      <button type="button" className="apply-guests" onClick={close}>Done</button>
    </div>}
  </div>;
}
