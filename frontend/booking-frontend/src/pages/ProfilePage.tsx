import { useAuth } from '../useAuth';
import { useProfile } from '../useProfile';
import GuestEditor from '../components/GuestEditor';
import DeleteAccount from '../components/DeleteAccount';
import GuestDownload from '../components/GuestDownload';
import RoomOrderChoice from '../components/RoomOrderChoice';
import BookingHistory from '../components/BookingHistory';

export default function ProfilePage() {
  const { authed, user, logout } = useAuth();
  const { profile } = useProfile();
  const displayName = profile ? `${profile.firstName} ${profile.lastName}` : user?.name;
  if (!authed) return null;

  return (
    <div className="page">
      <div className="profile-card">
        {user?.picture
          ? <img src={user.picture} alt={user.name ?? ''} className="profile-avatar" />
          : <div className="profile-avatar-placeholder">
              {displayName?.[0]?.toUpperCase() || user?.email?.[0]?.toUpperCase() || '?'}
            </div>
        }
        <div className="profile-info">
          <h1 className="profile-name">{displayName || 'My profile'}</h1>
          {user?.email && <p className="profile-email">{user.email}</p>}
          <p className="profile-id">Signed in with Google</p>
        </div>
        <button className="nav-btn-outline profile-logout" onClick={logout}>Sign out</button>
      </div>
      <GuestEditor />
      {user && <RoomOrderChoice key={user.sub} owner={user.sub} />}
      {user && <GuestDownload key={user.sub} owner={user.sub} />}
      <h2>My bookings</h2>
      <BookingHistory />
      {user && (user.role === '' || user.role === 'guest') && <DeleteAccount key={user.sub} owner={user.sub} />}
    </div>
  );
}
