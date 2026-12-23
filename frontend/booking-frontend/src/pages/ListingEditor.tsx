import { useState, type FormEvent, type ReactNode } from 'react';
import { GatewayError, saveListing, type GalleryPhoto, type Listing } from '../api/gateway';
import { previewUrl } from '../photo';
import Icon from '../components/Icon';

type Props = {
  owner: string;
  listing: Listing;
  readFields: (fields: FormData) => Parameters<typeof saveListing>[2];
  children: ReactNode;
  cancel: () => void;
  refresh: (saved: boolean) => Promise<void>;
};

function Photo({ url }: { url?: string }) {
  const [failed, setFailed] = useState('');
  return !url || failed === url
    ? <span>{url ? 'Preview unavailable' : <Icon name="hotel" size={38} />}</span>
    : <img src={previewUrl(url, 650)} alt="" referrerPolicy="no-referrer" onError={() => setFailed(url)} />;
}

function errorMessage(err: unknown) {
  if (err instanceof GatewayError) {
    if (err.status === 412) return 'Someone else saved changes. Reload the latest version before editing again.';
    if (err.status === 409) return err.message.includes('active_stay')
      ? 'An upcoming or ongoing stay protects the location, room details and existing amenities. You can still edit the property name, description and photos.'
      : 'That property or room number already exists.';
    if (err.status === 400) return 'Check the required fields and photo links.';
    if (err.status === 403) return 'Check your property access and sign in again.';
  }
  return 'Could not confirm the changes. Reload the catalogue to check the result.';
}

export default function ListingEditor({ owner, listing, readFields, children, cancel, refresh }: Props) {
  const [photos, setPhotos] = useState<GalleryPhoto[]>(() =>
    (listing.item.images ?? []).map(({ url, title, ...image }) =>
      ({ url, title: title ?? '', description: 'description' in image ? String(image.description ?? '') : undefined })));
  const [link, setLink] = useState('');
  const [linkError, setLinkError] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [stale, setStale] = useState(false);
  const property = listing.kind === 'property';
  const [name, setName] = useState(property ? listing.item.name : listing.item.room_number);
  const [subtitle, setSubtitle] = useState(property ? listing.item.city : listing.item.room_type);

  function addPhoto() {
    const url = link.trim();
    const parsed = URL.canParse(url) ? new URL(url) : null;
    if (!parsed || !/^https:\/\//i.test(url) || parsed.username || parsed.password) {
      setLinkError('Enter an HTTPS link without sign-in details.');
      return;
    }
    if (photos.some(photo => photo.url === url)) {
      setLinkError('This photo is already in the gallery.');
      return;
    }
    setPhotos([...photos, { url, title: '' }]);
    setLink('');
    setLinkError('');
  }
  function move(from: number, to: number) {
    const next = [...photos];
    next.splice(to, 0, ...next.splice(from, 1));
    setPhotos(next);
  }
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || stale) return;
    if (link.trim()) {
      setLinkError('Add this photo or clear the link before saving.');
      event.currentTarget.querySelector<HTMLInputElement>('[type=url]')?.focus();
      return;
    }
    setError('');
    setBusy(true);
    try {
      await saveListing(owner, listing, readFields(new FormData(event.currentTarget)), photos);
      await refresh(true);
    } catch (err) {
      setStale(err instanceof GatewayError && err.status === 412);
      setError(errorMessage(err));
    } finally { setBusy(false); }
  }
  return <div className="studio">
    <div className="studio-top">
      <div><small>Property management</small><h1>Edit {property ? 'property' : 'accommodation'}</h1></div>
      <button disabled={busy} onClick={cancel}>← Back to properties</button>
    </div>
    <form className="studio-editor" onSubmit={submit}>
      <fieldset disabled={busy} onChange={event => {
        const field = event.target;
        if (!(field instanceof HTMLInputElement)) return;
        if (field.name === 'name' || field.name === 'number') setName(field.value);
        if (field.name === 'city' || field.name === 'type') setSubtitle(field.value);
      }}>
        {children}
        <section className="studio-panel studio-gallery">
          <div className="studio-top"><h2>Photo gallery</h2><small>{photos.length} / 12 photos</small></div>
          <p>The first photo is the cover. Changes go live when you save.</p>
          {photos.length < 12 && <div className="studio-add">
            <label>Photo URL<input type="url" maxLength={1000} value={link} placeholder="https://…"
              onChange={e => { setLink(e.target.value); setLinkError(''); }}
              onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); addPhoto(); } }} /></label>
            <button type="button" onClick={addPhoto}>+ Add photo</button>
          </div>}
          {linkError && <p className="error" role="alert">{linkError}</p>}
          {photos.map((photo, i) => <div key={photo.url} className="studio-image">
            <div className="studio-frame"><Photo url={photo.url} /><b>{i ? i + 1 : 'Cover'}</b></div>
            <div>
              <label>Caption<input maxLength={200} value={photo.title} placeholder="Describe this photo"
                onChange={e => setPhotos(photos.map(p => p === photo ? { ...p, title: e.target.value } : p))} /></label>
              <div className="studio-actions">
                <button type="button" disabled={!i} aria-label={`Move photo ${i+1} up`} onClick={() => move(i, i-1)}>↑</button>
                <button type="button" disabled={i === photos.length-1} aria-label={`Move photo ${i+1} down`} onClick={() => move(i, i+1)}>↓</button>
                {!!i && <button type="button" onClick={() => move(i, 0)}>Make cover</button>}
                <button type="button" className="remove" onClick={() => setPhotos(photos.filter(p => p !== photo))}>Remove</button>
              </div>
            </div>
          </div>)}
        </section>
      </fieldset>
      <aside className="studio-panel studio-price">
        <small>Cover preview</small>
        <div className="studio-frame"><Photo url={photos[0]?.url} /></div>
        <div><h2>{name || '—'}</h2><p>{subtitle}</p></div>
        <p>Nightly rates and existing bookings stay the same.</p>
        {error && <p role="alert" className="error">{error}</p>}
        {stale ? <button type="button" className="primary-btn" onClick={() => refresh(false)}>Reload catalogue</button>
          : <button className="primary-btn" disabled={busy}>{busy ? 'Saving…' : 'Save changes'}</button>}
        <button type="button" disabled={busy} onClick={cancel}>Cancel</button>
      </aside>
    </form>
  </div>;
}
