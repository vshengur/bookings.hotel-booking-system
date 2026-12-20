import { Link } from 'react-router-dom';
import type { GuestContact } from '../types';

export default function GuestContactStatus({ status }: { status?: GuestContact }) {
  if (!status || status === 'disabled') return null;
  if (status === 'unavailable') return <p className="hint">Guest contact is temporarily unavailable.</p>;
  if (status === 'found') return <p>Contact email on file</p>;
  return <p>Contact email unavailable. <Link to="/profile">Check your profile</Link></p>;
}
