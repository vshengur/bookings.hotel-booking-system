import { useEffect, useState, type ReactNode } from 'react';
import { isAuthenticated, getUserInfo, logout as authLogout, type UserInfo } from './auth';
import { AuthContext } from './useAuth';
import ProfileProvider from './ProfileProvider';

export function AuthProvider({ children }: { children: ReactNode }) {
  const [authed, setAuthed] = useState(isAuthenticated);
  const [user, setUser]     = useState<UserInfo | null>(getUserInfo);

  function login() {
    setAuthed(isAuthenticated());
    setUser(getUserInfo());
  }

  useEffect(() => {
    // Rebuild the guest's inbox when another tab signs in or out.
    window.addEventListener('storage', login);
    const expiry = user ? window.setTimeout(login, Math.max(0, user.expiresAt - Date.now() + 50)) : undefined;
    return () => {
      window.removeEventListener('storage', login);
      window.clearTimeout(expiry);
    };
  }, [user]);

  function logout() {
    authLogout();
    setAuthed(false);
    setUser(null);
  }


  return (
    <AuthContext.Provider value={{ authed, user, login, logout }}>
      {user ? <ProfileProvider key={user.sub} user={user}>{children}</ProfileProvider> : children}
    </AuthContext.Provider>
  );
}
