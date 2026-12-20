import { BrowserRouter, Routes, Route, useNavigate } from 'react-router-dom';
import SearchPage       from './pages/SearchPage';
import RoomDetailsPage  from './pages/RoomDetailsPage';
import BookingFormPage  from './pages/BookingFormPage';
import PaymentPage      from './pages/PaymentPage';
import ConfirmationPage from './pages/ConfirmationPage';
import MyBookingsPage   from './pages/MyBookingsPage';
import ProfilePage      from './pages/ProfilePage';
import HotelPage        from './pages/HotelPage';
import { SearchProvider } from './SearchContext';
import { AuthProvider } from './AuthContext';
import { useAuth } from './useAuth';
import { useProfile } from './useProfile';
import BookingInbox from './components/BookingInbox';
import { lazy, Suspense } from 'react';

const LocalCheck = globalThis.location.origin === 'http://localhost:5174' && import.meta.env.VITE_GATEWAY_URL === ''
  ? lazy(() => import('./pages/LocalCheck'))
  : null;

const GATEWAY = import.meta.env.VITE_GATEWAY_URL ?? 'http://localhost:8080';

async function handleGoogleLogin() {
  try {
    const res = await fetch(`${GATEWAY}/api/auth/login`, { redirect: 'manual', credentials: 'include' });
    if (res.type === 'opaqueredirect' || res.status === 302) {
      globalThis.location.href = `${GATEWAY}/api/auth/login`;
      return;
    }
    const data = await res.json().catch(() => null);
    globalThis.location.href = data?.auth_url ?? `${GATEWAY}/api/auth/login`;
  } catch {
    globalThis.location.href = `${GATEWAY}/api/auth/login`;
  }
}

function PrivatePage({ children }: { children: React.ReactNode }) {
  return useAuth().authed ? children : <button onClick={handleGoogleLogin}>Sign in with Google</button>;
}

function ProfileLink() {
  const navigate = useNavigate();
  const { user } = useAuth();
  const { profile } = useProfile();
  const name = profile ? `${profile.firstName} ${profile.lastName}` : user?.name || user?.email || 'User';
  return <button className="nav-btn user-chip" aria-label={`My profile, ${name}`} onClick={() => navigate('/profile')}>
    {user?.picture ? <img src={user.picture} alt="" className="user-avatar" />
      : <span className="user-avatar-placeholder">{name[0].toUpperCase()}</span>}
    <span className="user-name">{name}</span>
  </button>;
}

function Header() {
  const navigate = useNavigate();
  const { authed, user, logout } = useAuth();

  return (
    <header className="app-header">
      <button className="app-logo nav-btn-plain" onClick={() => navigate('/')}>
        Hotel Booking — PoC
      </button>
      <nav className="app-nav">
        {authed && (
          <>
            <button className="nav-btn" onClick={() => navigate('/my-bookings')}>My bookings</button>
            {user && <BookingInbox key={user.sub} />}
            {user && <ProfileLink />}
            <button className="nav-btn nav-btn-outline" onClick={logout}>Sign out</button>
          </>
        )}
        {!authed && (
          <>
              <button className="nav-btn nav-btn-outline" onClick={() => void handleGoogleLogin()}>Sign in</button>

          </>
        )}
      </nav>
    </header>
  );
}

export default function App() {
  return (
    <BrowserRouter>
      <AuthProvider>
        <SearchProvider>
          <Header />
          <main>
            <Routes>
              {LocalCheck && <Route path="/poc-check" element={<PrivatePage><Suspense fallback="Loading…"><LocalCheck /></Suspense></PrivatePage>} />}
              <Route path="/"                        element={<SearchPage />} />
              <Route path="/rooms/:id"               element={<RoomDetailsPage />} />
              <Route path="/hotels/:id"              element={<HotelPage />} />
              <Route path="/booking"                 element={<PrivatePage><BookingFormPage /></PrivatePage>} />
              <Route path="/payment/:bookingId"      element={<PrivatePage><PaymentPage /></PrivatePage>} />
              <Route path="/confirmation/:bookingId" element={<PrivatePage><ConfirmationPage /></PrivatePage>} />
              <Route path="/my-bookings"             element={<PrivatePage><MyBookingsPage /></PrivatePage>} />
              <Route path="/profile"                 element={<PrivatePage><ProfilePage /></PrivatePage>} />
            </Routes>
          </main>
        </SearchProvider>
      </AuthProvider>
    </BrowserRouter>
  );
}
