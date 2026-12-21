import { useEffect, useState } from 'react';
import { assignedProperties, assignManager, changePropertyRole, roleAccounts, type RoleAccount } from '../api/gateway';
import type { Hotel } from '../types';

export default function AccountRoles({ owner, hotels, close }: { owner: string; hotels: Hotel[]; close: () => void }) {
  const [people, setPeople] = useState<RoleAccount[]>();
  const [query, setQuery] = useState('');
  const [person, setPerson] = useState<RoleAccount>();
  const [properties, setProperties] = useState<number[]>();
  const [confirm, setConfirm] = useState<number | 'role'>();
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const [revision, setRevision] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    roleAccounts(signal).then(list => {
      if (!signal.aborted) setPeople(list);
    }).catch(() => { if (!signal.aborted) setError('Could not load accounts.'); });
    return () => controller.abort();
  }, [revision]);

  useEffect(() => {
    if (!person) return;
    const controller = new AbortController();
    assignedProperties(person.id, controller.signal).then(ids => {
      if (!controller.signal.aborted) setProperties(ids);
    }).catch(() => { if (!controller.signal.aborted) setError('Could not verify property assignments.'); });
    return () => controller.abort();
  }, [person, revision]);

  function select(account?: RoleAccount) {
    setConfirm(undefined);
    setPerson(account);
    setProperties(undefined);
    setNotice('');
    setError('');
    window.scrollTo({ top: 0 });
  }
  function reload() {
    select();
    setPeople(undefined);
    setRevision(n => n + 1);
  }
  const next = person?.role === 'guest' ? 'manager' : 'guest';
  async function save() {
    if (!person || busy || !confirm) return;
    setBusy(true);
    setNotice('');
    try {
      if (confirm === 'role') {
        await changePropertyRole(owner, person, next);
        reload();
        setNotice(`${person.email} is now a ${next}. They need to sign in again.`);
      } else {
        await assignManager(owner, confirm, person.id, false);
        setProperties(undefined);
        setConfirm(undefined);
        setRevision(n => n + 1);
        setNotice('Property access removed. The account role is unchanged.');
      }
    } catch {
      setError('Could not confirm this change. Reload accounts to review the latest role and assignments.');
    } finally { setBusy(false); }
  }
  const results = people?.filter(p => (p.name + ' ' + p.email).toLowerCase().includes(query.toLowerCase().trim()));
  const propertyName = (id: number) => hotels.find(h => h.id === id)?.name ?? 'Property #' + id;
  return <div className="studio">
    <div className="studio-top"><div><small>Administration</small><h1>Account roles</h1></div>
      <button disabled={busy} onClick={() => person ? select() : close()}>← Back to {person ? 'accounts' : 'properties'}</button>
    </div>
    {notice && <p className="studio-success" role="status">{notice}</p>}
    {error ? <div role="alert">{error} <button onClick={reload}>Reload accounts</button></div> :
      !people ? <p role="status">Loading accounts…</p> :
      !person ? <section className="studio-panel">
        <label>Find an account<input type="search" placeholder="Name or email" value={query} onChange={e => setQuery(e.target.value)} /></label>
        <p>Managers can edit listings, set rates and close dates only at assigned properties.</p>
        {results?.map(p => <button className="role-person" key={p.id} onClick={() => select(p)}>
          <b aria-hidden="true">{(p.name || p.email)[0]?.toUpperCase()}</b>
          <span>{p.name || p.email}{p.name && <em>{p.email}</em>}</span><small>{p.role}</small> →
        </button>)}
        {!results?.length && <p>No matching accounts.</p>}
      </section> : <section className="studio-panel role-review">
        <small>Current role · {person.role}</small><h2>{person.name || person.email}</h2>
        {person.name && <p>{person.email}</p>}
        {!properties ? <p role="status">Checking assignments…</p> : properties.length ? <>
          <p>Remove access to each property before changing this role.</p>
          {properties.map(id => <div className="studio-row" key={id}><strong>{propertyName(id)}</strong>
            <button disabled={!!confirm} onClick={() => setConfirm(id)}>Remove access</button></div>)}
        </> : <>
          <p>No properties assigned. {next === 'manager' ? 'After changing the role, use Manage access on a property to grant editing rights.' : 'Switching to guest removes access to the manager workspace.'}</p>
          {!confirm && <button onClick={() => setConfirm('role')}>Make {next}</button>}
        </>}
        {!!confirm && <div className="studio-success">
          <strong>{confirm === 'role' ? `Change ${person.email} to ${next}?` : `Remove ${person.email} from ${propertyName(confirm)}?`}</strong>
          <p>{confirm === 'role' ? 'Current sessions will expire. A new sign-in is required.' : 'They will lose access to this property immediately.'}</p>
          <div className="studio-actions"><button disabled={busy} onClick={() => setConfirm(undefined)}>Cancel</button>
            <button className="primary-btn" disabled={busy} onClick={save}>{busy ? 'Saving…' : confirm === 'role' ? 'Confirm role' : 'Confirm removal'}</button></div>
        </div>}
      </section>}
  </div>;
}
