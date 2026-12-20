import { useRef, useState, type FormEvent } from 'react';
import { deleteAccount } from '../api/gateway';
import { useAuth } from '../useAuth';
import { getToken, getUserInfo } from '../auth';
import { useNavigate } from 'react-router-dom';

export default function DeleteAccount({ owner }: { owner: string }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [confirmation, setConfirmation] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const { logout } = useAuth();
  const navigate = useNavigate();

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (confirmation !== 'DELETE' || busy) return;
    setError('');
    setBusy(true);
    const token = getToken();
    try {
      const result = await deleteAccount(owner, confirmation);
      if (token !== getToken() || getUserInfo()?.sub !== owner) return;
      if (result === 'deleted' || result === 'pending') {
        dialog.current?.close();
        logout();
        navigate('/', { replace: true, state: { accountDeleted: result === 'deleted', deletionPending: result === 'pending' } });
        return;
      }
      setError(result === 'active_booking'
        ? 'You have an active booking or a room update in progress. Wait for check-out or resolve it in My bookings.'
        : result === 'unsettled_payment'
        ? 'A payment or refund needs to be settled. Check My bookings before trying again.'
        : result === 'session'
        ? 'Your session is no longer valid. Sign out to continue.'
        : 'We couldn’t confirm deletion. If your account is still active in a few minutes, try again.');
    } catch {
      setError('We lost the connection. Deletion may still finish. Check your account before trying again.');
    } finally { setBusy(false); }
  }

  return <section className="account-closure">
    <button type="button" className="delete-link" onClick={() => {
      setConfirmation('');
      setError('');
      dialog.current?.showModal();
    }}>Delete my account</button>
    <dialog ref={dialog} aria-labelledby="close-title" aria-describedby="close-details"
      onCancel={e => { if (busy) e.preventDefault(); }}>
      <form onSubmit={submit}>
        <h2 id="close-title">Delete your hotel account?</h2>
        <div id="close-details">
          <p>This permanently removes your hotel profile, inbox and settings. Your Google account stays active.</p>
          <p>We keep booking and payment records without your account link. You won’t have access to your history if you sign in again.</p>
          <p>Download a copy first if you need it. Active bookings and unsettled payments can prevent deletion.</p>
        </div>
        <label htmlFor="confirm-delete">Type <strong>DELETE</strong> to confirm</label>
        <input id="confirm-delete" autoComplete="off" spellCheck={false} value={confirmation}
          onChange={e => setConfirmation(e.target.value)} disabled={busy} />
        {error && <p role="alert">{error}</p>}
        <div className="closure-actions">
          <button type="button" disabled={busy} onClick={() => dialog.current?.close()}>Cancel</button>
          <button type="submit" className="delete-confirm" disabled={confirmation !== 'DELETE' || busy}>
            {busy ? 'Deleting…' : 'Permanently delete'}
          </button>
        </div>
      </form>
    </dialog>
  </section>;
}
