import { useState, type ReactNode } from 'react';
import { SearchContext } from './useSearch';
import type { SearchParams } from './types';

const LS_KEY = 'search_params';

function today()    { return new Date().toISOString().slice(0, 10); }
function tomorrow() {
  return new Date(Date.now() + 86400000).toISOString().slice(0, 10);
}

const DEFAULT_PARAMS: SearchParams = {
  hotelQuery: '',
  propertyType: '',
  checkIn:  today(),
  checkOut: tomorrow(),
  adults:   2,
  children: 0,
};

function readFromStorage(): SearchParams {
  try {
    const raw = localStorage.getItem(LS_KEY);
    if (raw) {
      const stored = JSON.parse(raw) as Partial<SearchParams>;
      const params = { ...DEFAULT_PARAMS, ...stored };
      if (!params.checkIn || params.checkIn < today() || !params.checkOut || params.checkOut <= params.checkIn) {
        params.checkIn = today();
        params.checkOut = tomorrow();
      }
      if (!Number.isInteger(params.adults) || params.adults < 1 || params.adults > 10) params.adults = DEFAULT_PARAMS.adults;
      if (!Number.isInteger(params.children) || params.children < 0 || params.children > 10) params.children = 0;
      return params;
    }
  } catch { /* ignore */ }
  return DEFAULT_PARAMS;
}

export function SearchProvider({ children }: { children: ReactNode }) {
  const [params, setParamsState] = useState<SearchParams>(readFromStorage);

  function setParams(p: SearchParams) {
    setParamsState(p);
    try { localStorage.setItem(LS_KEY, JSON.stringify(p)); } catch { /* Session-only search. */ }
  }

  return (
    <SearchContext.Provider value={{ params, setParams }}>
      {children}
    </SearchContext.Provider>
  );
}
