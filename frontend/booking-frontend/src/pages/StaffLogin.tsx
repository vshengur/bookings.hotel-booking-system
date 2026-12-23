import { useState, type FormEvent } from 'react';
import { acceptStaffToken } from '../auth';
import { useAuth } from '../useAuth';
import './staff.css';

export default function StaffLogin({ gateway }: { gateway: string }) {
  const { login, user } = useAuth();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function signIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const form = event.currentTarget;
    const data = new FormData(form);
    setBusy(true);
    setError('');
    try {
      const response = await fetch(gateway + '/api/auth/staff/login', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: data.get('email'), password: data.get('password') }),
        redirect: 'error', signal: AbortSignal.timeout(15000),
      });
      if (response.status === 429) return setError('Too many attempts. Try again in a minute.');
      if (response.status === 401) return setError('Check your staff email and password.');
      if (!response.ok) throw new Error();
      acceptStaffToken((await response.json()).token);
      form.reset();
      login();
    } catch {
      setError('Staff sign-in is unavailable. Please try again.');
    } finally {
      setBusy(false);
    }
  }

  return <form className="staff-login" onSubmit={signIn}>
    <img src="/mark.svg" width="44" height="44" alt="" />
    <h1>Staff sign in</h1>
    <p>Manage properties, rooms and nightly rates with your staff account.</p>
    {user && <p role="alert">This guest account cannot manage properties. Signing in will switch accounts across tabs.</p>}
    <label>Work email<input type="email" name="email" autoComplete="username" required maxLength={254} /></label>
    <label>Password<input type="password" name="password" autoComplete="current-password" required maxLength={72} /></label>
    {error && <p role="alert">{error}</p>}
    <button className="primary-btn" disabled={busy}>{busy ? 'Signing in…' : 'Sign in to manage'}</button>
  </form>;
}
