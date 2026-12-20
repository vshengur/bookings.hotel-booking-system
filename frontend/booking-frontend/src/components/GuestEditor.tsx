import { useState, type FormEvent } from 'react';
import { GatewayError, type GuestDetails } from '../api/gateway';
import { useAuth } from '../useAuth';
import { initialDetails, useProfile } from '../useProfile';

const preferences = {
  roomType: { label: 'Room type', options: { single: 'Single', double: 'Double', twin: 'Twin', suite: 'Suite', deluxe: 'Deluxe', penthouse: 'Penthouse' } },
  floor: { label: 'Floor', options: { low: 'Lower floor', high: 'Higher floor' } },
};
const fields = ['roomType', 'floor'] as const;
const defaults = { roomType: '', floor: '' };

export default function GuestEditor() {
  const { user } = useAuth();
  const { profile, state, save, reload } = useProfile();
  const [draft, setDraft] = useState<GuestDetails | null>(null);
  const [saving, setSaving] = useState(false);
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState('');
  const [conflict, setConflict] = useState(false);

  function edit() {
    const { firstName, lastName, dateOfBirth, phone, address } = profile ?? initialDetails(user?.name);
    setDraft({ firstName, lastName, dateOfBirth, phone, address, preferences: profile?.preferences ?? defaults });
    setSaved(false);
    setError('');
    setConflict(false);
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!draft || saving) return;
    if (!draft.firstName.trim() || !draft.lastName.trim()) {
      setError('Enter both your first and last name.');
      return;
    }
    setSaving(true);
    setError('');
    try {
      await save(draft);
      setDraft(null);
      setSaved(true);
    } catch (e) {
      if (e instanceof GatewayError && e.status === 409) {
        setConflict(true);
        setError('Your profile already exists. Reload it before editing.');
      } else {
        setError(e instanceof GatewayError && e.status === 400
          ? 'Check your name, phone number and date of birth.'
          : 'Could not save your changes. Please try again.');
      }
    } finally { setSaving(false); }
  }

  if (state === 'loading') return <p role="status">Loading guest details…</p>;
  if (state === 'error') return <section className="guest-panel">
    <p role="alert">Guest details are temporarily unavailable.</p>
    <button onClick={reload}>Try again</button>
  </section>;
  const address = profile?.address;
  return <section className="guest-panel" aria-labelledby="details-title">
    <div className="guest-toolbar">
      <h2 id="details-title">Guest details</h2>
      {!draft && <button className="guest-edit" onClick={edit}>{profile ? 'Edit details' : 'Complete profile'}</button>}
    </div>
    {saved && <p className="guest-saved" role="status">Your changes have been saved.</p>}
    {!draft && (profile ? <dl className="guest-grid">
      <div><dt>Phone</dt><dd>{profile.phone || 'Not added'}</dd></div>
      <div><dt>Date of birth</dt><dd>{profile.dateOfBirth || 'Not added'}</dd></div>
      <div className="guest-wide"><dt>Address</dt>
        <dd>{[address?.street, address?.city, address?.postalCode, address?.country].filter(Boolean).join(', ') || 'Not added'}</dd>
      </div>
      {fields.map(key => <div key={key}><dt>Preferred {preferences[key].label.toLowerCase()}</dt>
        <dd>{Object.entries(preferences[key].options).find(([value]) => value === profile.preferences?.[key])?.[1] ?? 'No preference'}</dd>
      </div>)}
    </dl> : <p>Add your first and last name to complete your guest profile.</p>)}
    {draft && <form onSubmit={submit}>
      <fieldset className="guest-grid" disabled={saving || conflict}>
        <legend>First and last name are required. Other details are optional.</legend>
        <label>First name<input required maxLength={200} autoComplete="given-name" value={draft.firstName}
          onChange={e => setDraft({ ...draft, firstName: e.target.value })} /></label>
        <label>Last name<input required maxLength={200} autoComplete="family-name" value={draft.lastName}
          onChange={e => setDraft({ ...draft, lastName: e.target.value })} /></label>
        <label>Phone<input type="tel" autoComplete="tel" placeholder="+12125550123" maxLength={16}
          pattern="[+][1-9][0-9]{1,14}" title="Include + and the country code, without spaces" value={draft.phone}
          onChange={e => setDraft({ ...draft, phone: e.target.value })} /></label>
        <label>Date of birth<input type="date" autoComplete="bday" max={new Date().toISOString().slice(0, 10)}
          value={draft.dateOfBirth ?? ''} onChange={e => setDraft({ ...draft, dateOfBirth: e.target.value || null })} /></label>
        {([['street', 'Street address', 'street-address', 200], ['city', 'City', 'address-level2', 100],
          ['country', 'Country', 'country-name', 100], ['postalCode', 'Postal code', 'postal-code', 24]] as const)
          .map(([key, label, autoComplete, maxLength]) => <label key={key}>{label}
            <input autoComplete={autoComplete} maxLength={maxLength} value={draft.address[key]}
              onChange={e => setDraft({ ...draft, address: { ...draft.address, [key]: e.target.value } })} />
          </label>)}
      </fieldset>
      <fieldset className="guest-grid guest-preferences" disabled={saving || conflict}>
        <legend>Room preferences are subject to availability.</legend>
        {fields.map(key => <label key={key}>{preferences[key].label}
          <select value={draft.preferences?.[key] ?? ''} onChange={event => setDraft({
            ...draft, preferences: { ...defaults, ...draft.preferences, [key]: event.target.value },
          })}>
            <option value="">No preference</option>
            {Object.entries(preferences[key].options).map(([value, label]) =>
              <option key={value} value={value}>{label}</option>)}
          </select>
        </label>)}
      </fieldset>
      {error && <p className="error" role="alert">{error}</p>}
      <div className="guest-actions">
        {conflict ? <button type="button" onClick={() => { setDraft(null); reload(); }}>Reload profile</button> :
          <button type="submit" disabled={saving} className="primary-btn">{saving ? 'Saving…' : 'Save changes'}</button>}
        <button type="button" disabled={saving} onClick={() => setDraft(null)}>Cancel</button>
      </div>
    </form>}
  </section>;
}
