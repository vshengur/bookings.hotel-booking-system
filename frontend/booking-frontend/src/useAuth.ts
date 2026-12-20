import { createContext, useContext } from 'react';
import type { UserInfo } from './auth';

interface AuthContextValue {
  authed: boolean;
  user: UserInfo | null;
  login: () => void;
  logout: () => void;
}

export const AuthContext = createContext<AuthContextValue | null>(null);

export function useAuth() {
  const auth = useContext(AuthContext);
  if (!auth) throw new Error('useAuth requires AuthProvider');
  return auth;
}
