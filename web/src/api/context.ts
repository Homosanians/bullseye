import { createContext, useContext } from 'react';
import type { ApiClient } from './client';

/** The client every screen talks to; `main.tsx` and the tests decide what is behind it. */
export const ApiContext = createContext<ApiClient | null>(null);

export function useApi(): ApiClient {
  const client = useContext(ApiContext);
  if (!client) throw new Error('useApi needs an <ApiContext> provider above it');
  return client;
}
