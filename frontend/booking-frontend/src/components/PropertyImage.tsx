import { useState } from 'react';
import type { Hotel } from '../types';
import { previewUrl } from '../photo';
import Icon from './Icon';

export default function PropertyImage({ hotel }: { hotel: Hotel }) {
  const [failed, setFailed] = useState('');
  const photo = hotel.images?.find(image => image.is_primary) ?? hotel.images?.[0];
  if (!photo?.url || failed === photo.url) return <span className="photo-fallback"><Icon name="hotel" size={38} /></span>;
  const src = previewUrl(photo.url, 850);
  return <img src={src} alt="" loading="lazy" decoding="async" onError={() => setFailed(photo.url)} />;
}
