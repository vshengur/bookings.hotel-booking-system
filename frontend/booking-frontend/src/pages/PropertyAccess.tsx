import { useEffect, useState } from 'react';
import { assignManager, propertyAccess } from '../api/gateway';
import type { Hotel } from '../types';

type Access = Awaited<ReturnType<typeof propertyAccess>>;

export default function PropertyAccess({ owner, hotel }: { owner: string; hotel: Hotel }) {
  const [access, setAccess] = useState<Access>();
  const [revision, setRevision] = useState(0);
  const [selected, setSelected] = useState('');
  const [remove, setRemove] = useState('');
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');

  useEffect(() => {
    const controller = new AbortController();
    propertyAccess(hotel.id, controller.signal).then(data => {
      if (!controller.signal.aborted) setAccess(data);
    }).catch(() => {
      if (!controller.signal.aborted) setError('Could not load manager access.');
    });
    return () => controller.abort();
  }, [hotel.id, revision]);

  function reload() {
    setAccess(undefined);
    setSelected('');
    setRemove('');
    setError('');
    setRevision(n => n + 1);
  }

  async function change(id: string, grant: boolean) {
    if (saving || !id) return;
    setSaving(true);
    setMessage('');
    try {
      await assignManager(owner, hotel.id, id, grant);
      setMessage(grant ? 'Manager assigned.' : 'Access removed.');
      reload();
    } catch {
      setError('Could not confirm the change. Reload access before trying again.');
    } finally {
      setSaving(false);
    }
  }

  const available = access?.managers.filter(person => !access.assigned.includes(person.id));
  return <div className="property-access">
    <h2>Managers</h2>
    <p>Managers can edit {hotel.name}, publish stays, change prices and close dates.</p>
    {error ? <div role="alert">{error} <button onClick={reload}>Reload access</button></div> :
      !access ? <p role="status">Loading access…</p> : <>
        {access.assigned.map(id => {
          const person = access.managers.find(m => m.id === id);
          return <div className="access-member" key={id}>
            <span aria-hidden="true">{(person?.name || person?.email || '?')[0].toUpperCase()}</span>
            <div><strong>{person?.name || person?.email || 'Inactive manager'}</strong>
              <p>{person?.name ? person.email : !person ? id : 'Manager'}</p></div>
            {remove === id ? <div className="studio-actions">
              <button disabled={saving} onClick={() => setRemove('')}>Cancel</button>
              <button className="revoke" disabled={saving} onClick={() => change(id, false)}>Confirm removal</button>
            </div> : <button disabled={saving} onClick={() => { setRemove(id); setMessage(''); }}>Remove access</button>}
          </div>;
        })}
        {!access.assigned.length && <p>No managers assigned. Only administrators can edit this property.</p>}
        {!access.managers.length && <p>Use Account roles to make a guest a manager, then assign them here.</p>}
        {!!available?.length && <div className="access-grant">
          <label>Assign a manager<select value={selected} disabled={saving} onChange={e => setSelected(e.target.value)}>
            <option value="">Select an account</option>
            {available.map(m => <option key={m.id} value={m.id}>{m.name ? m.name + ' · ' : ''}{m.email}</option>)}
          </select></label>
          <button className="primary-btn" disabled={!selected || saving} onClick={() => change(selected, true)}>Assign manager</button>
        </div>}
        {message && <p role="status">{message}</p>}
      </>}
  </div>;
}
