import { createContext, useContext } from 'react';
import type { GuestDetails, GuestProfile } from './api/gateway';

export const ProfileContext = createContext<{
  profile: GuestProfile | null;
  state: 'loading' | 'ready' | 'missing' | 'error';
  reload: () => void;
  save: (details: GuestDetails) => Promise<void>;
} | null>(null);

export function useProfile() {
  const value = useContext(ProfileContext);
  if (!value) throw new Error('Expected a signed-in guest');
  return value;
}

export function initialDetails(name?: string): GuestDetails {
  const [firstName, ...rest] = (name ?? '').trim().split(/\s+/);
  return {
    firstName, lastName: rest.join(' '), phone: '', dateOfBirth: null,
    address: { street: '', city: '', country: '', postalCode: '' },
  };
}
