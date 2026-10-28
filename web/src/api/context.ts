import { createContext, useContext } from 'react';
import { createShareClient, type ApiClient, type ShareClient } from './client';

/** The client every screen talks to; `main.tsx` and the tests decide what is behind it. */
export const ApiContext = createContext<ApiClient | null>(null);

export function useApi(): ApiClient {
  const client = useContext(ApiContext);
  if (!client) throw new Error('useApi needs an <ApiContext> provider above it');
  return client;
}

/**
 * How the public share page makes its client for a token. The default talks to the box; a build
 * with the mocked API (`main.tsx`) and the tests hand their own fetch.
 */
export const ShareClientContext = createContext<(token: string) => ShareClient>((token) =>
  createShareClient(token),
);
