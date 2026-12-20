// The catalogue also accepts arbitrary URLs. Only resize the known photo CDN.
export function previewUrl(url: string, width: number) {
  return url.startsWith('https://images.unsplash.com/photo-') && !url.includes('?')
    ? `${url}?auto=format&fit=crop&w=${width}&q=80`
    : url;
}
