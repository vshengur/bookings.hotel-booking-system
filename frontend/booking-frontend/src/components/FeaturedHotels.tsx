import { Link } from 'react-router-dom';
import { PROPERTY_TYPE_LABEL, type Hotel } from '../types';
import Icon from './Icon';
import PropertyImage from './PropertyImage';

export default function FeaturedHotels({ hotels }: { hotels: Hotel[] }) {
  const seen = new Set<string>();
  const properties = hotels.filter(hotel => {
    const image = hotel.images?.[0]?.url;
    if (!image || seen.has(image)) return false;
    seen.add(image);
    return true;
  });
  if (!properties.length) return null;
  return <section className="featured" aria-labelledby="featured-title">
    <div className="section-line">
      <h2 id="featured-title">Places to explore</h2>
      <span>{new Set(hotels.map(h => h.city)).size} destinations</span>
    </div>
    <div className="featured-grid">
      {properties.map(hotel =>
        <Link className="featured-item" key={hotel.id} to={`/hotels/${hotel.id}`}>
          <div className="feature-photo"><PropertyImage hotel={hotel} />
            <span>{PROPERTY_TYPE_LABEL[hotel.property_type]}</span>
          </div>
          <div className="feature-text">
            <div><h3>{hotel.name}</h3><p><Icon name="pin" size={15} />{hotel.city}, {hotel.country}</p></div>
            <Icon name="arrow" />
          </div>
        </Link>)}
    </div>
  </section>;
}
