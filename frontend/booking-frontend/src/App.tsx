import { BrowserRouter, Routes, Route, useNavigate, useLocation, NavLink, Link, useNavigationType } from 'react-router-dom';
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
import { lazy, Suspense, useLayoutEffect } from 'react';
import StaffLogin from './pages/StaffLogin';
import Icon from './components/Icon';

const Catalogue = lazy(() => import('./pages/Catalogue'));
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

function ManagePage() {
  const { user } = useAuth();
  if (user?.role !== 'admin' && user?.role !== 'manager') return <StaffLogin gateway={GATEWAY} />;
  return <Suspense fallback="Loading catalogue…"><Catalogue key={user.sub + user.role} /></Suspense>;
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
  const { authed, user, logout } = useAuth();

  return (
    <header className="app-header">
      <Link className="app-logo" to="/">
        <img src="/mark.svg" width="36" height="36" alt="" />Hotel Booking
      </Link>
      <nav className="app-nav" aria-label="Main">
        <NavLink className="nav-btn discover-link" to="/">Explore</NavLink>
        {authed && (
          <>
            {(user?.role === 'admin' || user?.role === 'manager') && <NavLink className="nav-btn trips-link" to="/manage" aria-label="Manage properties">
              <Icon name="hotel" size={18} /><span>Manage</span></NavLink>}
            <NavLink className="nav-btn trips-link" to="/my-bookings" aria-label="My bookings">
              <Icon name="suitcase" size={18} /><span>My bookings</span>
            </NavLink>
            {user && <BookingInbox key={user.sub} />}
            {user && <ProfileLink />}
            <button className="nav-btn logout-link" aria-label="Sign out" title="Sign out" onClick={logout}><Icon name="logout" size={18}/><span>Sign out</span></button>
          </>
        )}
        {!authed && (
          <>
              <button className="nav-btn nav-btn-outline" onClick={() => void handleGoogleLogin()}>Sign in with Google</button>

          </>
        )}
      </nav>
    </header>
  );
}

function Page({ children }: { children: React.ReactNode }) {
  const { pathname } = useLocation();
  const navigation = useNavigationType();
  useLayoutEffect(() => {
    if (navigation !== 'POP') window.scrollTo({ top: 0, behavior: 'instant' });
  }, [pathname, navigation]);
  return <main key={pathname} className={pathname === '/' ? 'catalogue' : 'interior'}>{children}
    {pathname === '/' && <footer className="staff-access"><Link to="/manage">Staff access</Link></footer>}
  </main>;
}

export default function App() {
  return (
    <BrowserRouter>
      <AuthProvider>
        <SearchProvider>
          <Header />
          <Page>
            <Routes>
              {LocalCheck && <Route path="/poc-check" element={<PrivatePage><Suspense fallback="Loading…"><LocalCheck /></Suspense></PrivatePage>} />}
              <Route path="/"                        element={<SearchPage />} />
              <Route path="/manage"                  element={<ManagePage />} />
              <Route path="/rooms/:id"               element={<RoomDetailsPage />} />
              <Route path="/hotels/:id"              element={<HotelPage />} />
              <Route path="/booking"                 element={<PrivatePage><BookingFormPage /></PrivatePage>} />
              <Route path="/payment/:bookingId"      element={<PrivatePage><PaymentPage /></PrivatePage>} />
              <Route path="/confirmation/:bookingId" element={<PrivatePage><ConfirmationPage /></PrivatePage>} />
              <Route path="/my-bookings"             element={<PrivatePage><MyBookingsPage /></PrivatePage>} />
              <Route path="/profile"                 element={<PrivatePage><ProfilePage /></PrivatePage>} />
            </Routes>
          </Page>
        </SearchProvider>
      </AuthProvider>
    </BrowserRouter>
  );
}
