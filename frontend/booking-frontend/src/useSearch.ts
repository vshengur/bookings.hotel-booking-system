import { createContext, useContext } from 'react';
import type { SearchParams } from './types';

interface SearchContextValue {
  params: SearchParams;
  setParams: (p: SearchParams) => void;
}

export const SearchContext = createContext<SearchContextValue | null>(null);

export function useSearch() {
  const search = useContext(SearchContext);
  if (!search) throw new Error('useSearch requires SearchProvider');
  return search;
}
