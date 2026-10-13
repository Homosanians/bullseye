// The open font is bundled with the app: a box without internet access must render the same.
import '@fontsource/lato/400.css';
import '@fontsource/lato/700.css';
import './styles/tokens.css';
import './styles/base.css';

import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { createApiClient, type Fetch } from './api/client';
import { ApiContext } from './api/context';
import { App } from './App';

async function start() {
  // No control plane exists yet. Builds made with VITE_API_MOCK=1 (development and e2e)
  // answer the API in memory; in any other build the mock is not part of the bundle.
  let mockFetch: Fetch | undefined;
  if (import.meta.env.VITE_API_MOCK === '1') {
    mockFetch = (await import('./api/mock')).createMockFetch();
  }

  const root = document.getElementById('root');
  if (!root) throw new Error('index.html has no #root element');

  createRoot(root).render(
    <StrictMode>
      <ApiContext value={createApiClient({ fetch: mockFetch })}>
        <App />
      </ApiContext>
    </StrictMode>,
  );
}

void start();
