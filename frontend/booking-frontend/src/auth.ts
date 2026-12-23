const TOKEN_KEY = 'auth_token';
const GUEST_KEY = 'guest_id';

export interface UserInfo {
  sub: string;
  expiresAt: number;
  role?: string;
  email?: string;
  name?: string;
  picture?: string;
}

export function getToken(): string | null {
  return localStorage.getItem(TOKEN_KEY);
}

function decodeJwtPayload(token: string): Record<string, unknown> {
  // atob() gives Latin-1 bytes; use TextDecoder to correctly handle UTF-8 (e.g. Cyrillic names)
  const base64 = token.split('.')[1].replaceAll('-', '+').replaceAll('_', '/');
  const bytes = Uint8Array.from(atob(base64), c => c.codePointAt(0) ?? 0);
  return JSON.parse(new TextDecoder().decode(bytes));
}

export function getUserInfo(token = getToken()): UserInfo | null {
  if (!token) return null;
  try {
    const payload = decodeJwtPayload(token);
    if (!payload.sub || typeof payload.exp !== 'number' || payload.exp * 1000 <= Date.now()) return null;
    return {
      sub:     (payload.sub     as string) ?? '',
      expiresAt: payload.exp * 1000,
      role: typeof payload.role === 'string' ? payload.role : undefined,
      email:   (payload.email   as string) ?? undefined,
      name:    (payload.name    as string) ?? (payload.email as string | undefined)?.split('@')[0] ?? undefined,
      picture: (payload.picture as string) ?? undefined,
    };
  } catch {
    return null;
  }
}

export function acceptStaffToken(token: string) {
  const user = getUserInfo(token);
  if (!token || (user?.role !== 'admin' && user?.role !== 'manager')) throw new Error('Invalid staff session');
  localStorage.setItem(TOKEN_KEY, token);
}

export function getGuestId(): string {
  const id = getUserInfo()?.sub;
  if (!id) throw new Error('Sign in with Google');
  return id;
}

export function isAuthenticated(): boolean {
  return !!getUserInfo();
}

export function logout() {
  localStorage.removeItem(TOKEN_KEY);
  localStorage.removeItem(GUEST_KEY);
}

// Call this on app start — picks up ?token= from the OAuth callback redirect
export function tryConsumeTokenFromUrl() {
  const params = new URLSearchParams(globalThis.location.search);
  const token = params.get('token');
  if (!token) return;

  localStorage.setItem(TOKEN_KEY, token);

  if (!isAuthenticated()) logout();
  // Clean token from URL without a page reload
  params.delete('token');
  const clean = params.toString();
  globalThis.history.replaceState({}, '', clean ? `?${clean}` : globalThis.location.pathname);
}
