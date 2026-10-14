// The open font is bundled with the app: a box without internet access must render the same.
import '@fontsource/lato/400.css';
import '@fontsource/lato/700.css';
import './styles/tokens.css';
import './styles/base.css';

import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { createApiClient, type Fetch } from './api/client';
import { ApiContext } from './api/context';
import { sessionLost } from './api/sessionLost';
import { App } from './App';
import { SessionGate } from './screens/SessionGate';

async function start() {
  // A control plane exists now, and a production build talks to it. Builds made with
  // VITE_API_MOCK=1 (development and e2e) still answer the API in memory, so the app can be
  // worked on without a box; in any other build the mock is not part of the bundle.
  let mockFetch: Fetch | undefined;
  if (import.meta.env.VITE_API_MOCK === '1') {
    mockFetch = (await import('./api/mock')).createMockFetch();
  }

  const root = document.getElementById('root');
  if (!root) throw new Error('index.html has no #root element');

  createRoot(root).render(
    <StrictMode>
      <ApiContext
        value={createApiClient({
          fetch: mockFetch,
          onSessionLost: () => {
            sessionLost.raise();
          },
        })}
      >
        <SessionGate>
          {(session, signOut) => <App session={session} onSignOut={signOut} />}
        </SessionGate>
      </ApiContext>
    </StrictMode>,
  );
}

void start();
