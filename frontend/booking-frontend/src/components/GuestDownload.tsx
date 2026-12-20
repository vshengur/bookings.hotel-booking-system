import { useEffect, useRef, useState } from 'react';
import Icon from './Icon';
import { guestArchive } from '../api/gateway';

export default function GuestDownload({ owner }: { owner: string }) {
  const request = useRef<AbortController | null>(null);
  const [state, setState] = useState<'ready' | 'loading' | 'done' | 'error'>('ready');
  useEffect(() => () => request.current?.abort(), []);

  async function download() {
    if (request.current) return;
    const controller = new AbortController();
    request.current = controller;
    setState('loading');
    try {
      const { file } = await guestArchive(owner, controller.signal);
      if (controller.signal.aborted) return;
      const url = URL.createObjectURL(file);
      try {
        const link = document.createElement('a');
        link.href = url;
        link.download = 'my-hotel-data.json';
        link.click();
        setState('done');
      } finally {
        window.setTimeout(() => URL.revokeObjectURL(url), 30000);
      }
    } catch {
      if (!controller.signal.aborted) setState('error');
    } finally {
      request.current = null;
    }
  }

  return <section className="guest-download" aria-labelledby="download-title">
    <div>
      <h2 id="download-title">Your data</h2>
      <p>Download your profile, privacy choices, bookings, payments and notifications in one JSON file. Keep it private.</p>
      <div role="status">{state === 'error' ? 'Could not prepare your file. Please try again.' :
        state === 'done' ? 'Download started.' : ''}</div>
    </div>
    <button type="button" disabled={state === 'loading'} onClick={() => void download()}>
      <Icon name="download" size={17} /> {state === 'loading' ? 'Preparing file…' : 'Download my data'}
    </button>
  </section>;
}
