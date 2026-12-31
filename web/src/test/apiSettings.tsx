import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockOptions } from '../api/mock';
import type { AccessToken } from '../api/types';
import { Settings } from '../screens/Settings';
import { ADMIN_ME, AsAdmin } from './asAdmin';

/* Settings › API over the mocked server, as its tests open it. */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

export interface Sent {
  method: string;
  url: string;
  body: string;
}

/** Draws the settings at the address. `over` answers in the server's place where a test needs another answer. */
export function renderApi(
  options: MockOptions = { accessTokens: 'demo' },
  over?: (fetch: Fetch) => Fetch,
) {
  const box = createMockControlPlane(Date.now(), options);
  const sent: Sent[] = [];
  const answering = over?.(box.fetch) ?? box.fetch;
  const api = createApiClient({
    fetch: (input, init) => {
      sent.push({
        method: init?.method ?? 'GET',
        url: input,
        body: typeof init?.body === 'string' ? init.body : '',
      });
      return answering(input, init);
    },
  });
  const drawn = render(
    <ApiContext value={api}>
      <AsAdmin me={options.as === undefined ? ADMIN_ME : { ...ADMIN_ME, isAdmin: false }}>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return { box, api, sent, unmount: drawn.unmount };
}

export const tokenTable = () => screen.findByRole('table', { name: 'Access tokens' });

export async function tokenRow(name: string): Promise<HTMLElement> {
  const cell = within(await tokenTable()).getByRole('button', { name: new RegExp(`^${name}`) });
  return cell.closest('tr') as HTMLElement;
}

/** Opens a token's panel, docked beside the list as on a wide screen. */
export async function openTokenPanel(name: string, user = userEvent.setup()): Promise<HTMLElement> {
  const row = await tokenRow(name);
  await user.click(within(row).getByRole('button', { name: new RegExp(`^${name}`) }));
  return screen.findByRole('complementary', { name });
}

/** Answers the list of tokens with its first one, changed as a test needs it. */
export const listingOne =
  (change: Partial<AccessToken>) =>
  (fetch: Fetch): Fetch =>
  async (input, init) => {
    const answer = await fetch(input, init);
    if (!input.endsWith('/access-tokens') || (init?.method ?? 'GET') !== 'GET') return answer;
    const { items } = (await answer.json()) as { items: AccessToken[] };
    return Response.json({ items: items.slice(0, 1).map((token) => ({ ...token, ...change })) });
  };
