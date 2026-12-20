import { useEffect, useState, type ReactNode } from 'react';
import { GatewayError, guestProfile, type GuestDetails, type GuestProfile } from './api/gateway';
import { ProfileContext, initialDetails } from './useProfile';
import type { UserInfo } from './auth';

export default function ProfileProvider({ user, children }: { user: UserInfo; children: ReactNode }) {
  const [profile, setProfile] = useState<GuestProfile | null>(null);
  const [state, setState] = useState<'loading' | 'ready' | 'missing' | 'error'>('loading');
  const [attempt, setAttempt] = useState(0);
  const [controller] = useState(() => new AbortController());
  const owner = user.sub;

  useEffect(() => () => controller.abort(), [controller]);
  useEffect(() => {
    const { signal } = controller;
    async function load() {
      try {
        return await guestProfile(owner, 'GET', signal);
      } catch (error) {
        if (!(error instanceof GatewayError && error.status === 404)) throw error;
      }
      const details = initialDetails(user.name);
      if (!details.firstName || !details.lastName || details.firstName.length > 200 || details.lastName.length > 200)
        return null;
      try {
        return await guestProfile(owner, 'POST', signal, details);
      } catch (error) {
        // Another tab may have completed registration first. Never overwrite an existing profile.
        if (error instanceof GatewayError && error.status === 409) return guestProfile(owner, 'GET', signal);
        throw error;
      }
    }
    load().then(result => {
      if (signal.aborted) return;
      setProfile(result);
      setState(result ? 'ready' : 'missing');
    }).catch(() => { if (!signal.aborted) setState('error'); });
  }, [owner, user.name, controller, attempt]);

  async function save(details: GuestDetails) {
    const result = await guestProfile(owner, profile ? 'PUT' : 'POST', controller.signal, details);
    setProfile(result);
    setState('ready');
  }

  function reload() {
    setState('loading');
    setAttempt(n => n + 1);
  }

  return <ProfileContext.Provider value={{ profile, state, reload, save }}>{children}</ProfileContext.Provider>;
}
