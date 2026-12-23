import { useState } from 'react';
import { label, suggestions } from '../amenities';
import type { Amenity } from '../types';

export default function AmenityEditor({ existing = [] }: { existing?: Amenity[] }) {
  const [selected, setSelected] = useState(existing);
  const [custom, setCustom] = useState<string[]>([]);
  const [name, setName] = useState('');
  const choices = [...new Set([...existing.map(a => a.name), ...Object.keys(suggestions), ...custom])];
  const cleaned = name.trim().replace(/\s+/g, ' ');
  const duplicate = choices.some(option => [option, label(option)].some(text => text.toLowerCase() === cleaned.toLowerCase()));
  function add() {
    if (selected.length >= 32 || !cleaned || duplicate) return;
    setCustom([...custom, cleaned]);
    setSelected([...selected, { name: cleaned, amenity_type: 'basic', description: '' }]);
    setName('');
  }
  return <section className="studio-panel amenity-editor">
    <div className="studio-top"><h2>Amenities</h2><small>{selected.length} / 32</small></div>
    <p>Select what this accommodation includes. Guests can filter by these amenities.</p>
    <div className="amenity-pills">
      {choices.map(option => {
        const checked = selected.some(a => a.name === option);
        return <button type="button" key={option} aria-pressed={checked} disabled={!checked && selected.length >= 32}
          onClick={() => setSelected(checked ? selected.filter(a => a.name !== option) :
            [...selected, existing.find(a => a.name === option) ?? { name: option, amenity_type: Object.prototype.hasOwnProperty.call(suggestions, option) ? suggestions[option] : 'basic', description: '' }])}>
          <span aria-hidden="true">{checked ? '✓' : '+'}</span> {label(option)}
        </button>;
      })}
    </div>
    <div className="studio-add">
      <label>Other amenity<input placeholder="e.g. Blackout curtains" maxLength={200} value={name}
        ref={input => { input?.setCustomValidity(name ? 'Add the amenity or clear this field before saving.' : ''); }}
        onChange={e => setName(e.target.value)} onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); add(); } }} /></label>
      <button type="button" disabled={!cleaned || duplicate || selected.length >= 32} onClick={add}>Add</button>
    </div>
    {duplicate && <p role="status">Already listed. Select it above.</p>}
    {selected.map(({ name, amenity_type, description, icon_url }) =>
      <input type="hidden" key={name} name="amenity" value={JSON.stringify({ name, amenity_type, description, icon_url })} />)}
  </section>;
}
