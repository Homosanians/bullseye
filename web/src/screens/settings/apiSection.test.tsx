import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane, type MockOptions } from '../../api/mock';
import type { AccessToken } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { formatDate, setBoxFormat } from '../../time/boxTime';
import { Settings } from '../Settings';

/*
 * Settings › API against the mocked server: the access tokens as a list, one token's panel, and what a program needs to begin.
 */

const DAY_MS = 86_400_000;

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

function renderApi(
  options: MockOptions = { accessTokens: 'demo' },
  over?: (fetch: Fetch) => Fetch,
) {
  const box = createMockControlPlane(Date.now(), options);
  const sent: { method: string; url: string; body: string }[] = [];
  const answering = over?.(box.fetch) ?? box.fetch;
  const api: ApiClient = createApiClient({
    fetch: (input, init) => {
      sent.push({
        method: init?.method ?? 'GET',
        url: input,
        body: typeof init?.body === 'string' ? init.body : '',
      });
      return answering(input, init);
    },
  });
  render(
    <ApiContext value={api}>
      <AsAdmin me={options.as === undefined ? ADMIN_ME : { ...ADMIN_ME, isAdmin: false }}>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return { box, api, sent };
}

const table = () => screen.findByRole('table', { name: 'Access tokens' });
const rowOf = async (name: string) => {
  const cell = within(await table()).getByRole('button', { name: new RegExp(`^${name}`) });
  return cell.closest('tr') as HTMLElement;
};
/** The panel of a token: docked beside the list, or a dialog over it where the page is narrow. */
const panelOf = (name: string) => screen.findByRole('complementary', { name });
async function openPanel(name: string, user = userEvent.setup()) {
  await user.click(within(await rowOf(name)).getByRole('button', { name: new RegExp(`^${name}`) }));
  return panelOf(name);
}
/** The value of a fact of the panel, or null when the panel does not say it. */
const factOf = (panel: HTMLElement, label: string) =>
  within(panel).queryByText(label, { selector: 'dt' })?.parentElement?.querySelector('dd')
    ?.textContent ?? null;

/** Answers the list of tokens with one, changed as a test needs it. */
const listing =
  (change: Partial<AccessToken>) =>
  (fetch: Fetch): Fetch =>
  async (input, init) => {
    const answer = await fetch(input, init);
    if (!/\/access-tokens$/.test(input) || (init?.method ?? 'GET') !== 'GET') return answer;
    const { items } = (await answer.json()) as { items: AccessToken[] };
    return Response.json({ items: items.slice(0, 1).map((token) => ({ ...token, ...change })) });
  };

beforeEach(() => {
  window.location.hash = '#/settings/api';
  setBoxFormat({ zone: 'UTC', clockFormat: '24h', dateFormat: 'dmy' });
});

afterEach(() => {
  setBoxFormat(null);
  vi.unstubAllGlobals();
});

test('each token says what it may do, on which cameras, until when, and when it was last used', async () => {
  renderApi();

  const automation = await rowOf('Home automation');
  expect(within(automation).getByText('Read, Mode')).toBeInTheDocument();
  expect(within(automation).getByText('All')).toBeInTheDocument();
  expect(within(automation).getByText(formatDate(Date.now() + 364 * DAY_MS))).toBeInTheDocument();

  const opener = await rowOf('Gate opener');
  expect(within(opener).getByText('Read, Images, Names')).toBeInTheDocument();
  expect(within(opener).getByText('1 camera')).toBeInTheDocument();

  // The modes are not about cameras.
  const keypad = await rowOf('Door keypad');
  expect(within(keypad).getByText('Mode')).toBeInTheDocument();
  expect(within(keypad).getByText('Not needed')).toBeInTheDocument();
  expect(within(keypad).getByText('Never')).toBeInTheDocument();
});

test('a token near its end says in how many days, and one past it that it expired', async () => {
  renderApi();

  expect(within(await rowOf('Gate opener')).getByText('Expires in 9 days')).toBeInTheDocument();
  expect(within(await rowOf('Old dashboard')).getByText('Expired')).toBeInTheDocument();
  expect(within(await rowOf('Home automation')).queryByText(/^Expire/)).not.toBeInTheDocument();
});

test('a token that ends within the day says today or in 1 day, never 0 days', async () => {
  vi.setSystemTime(new Date('2026-12-30T10:00:00Z'));
  try {
    renderApi(undefined, listing({ expires: '2026-12-30T20:00:00Z' }));
    expect(await screen.findByText('Expires today')).toBeInTheDocument();
  } finally {
    vi.useRealTimers();
  }
});

test('a token whose cameras are all gone reads none, not all', async () => {
  renderApi(undefined, listing({ cameras: [] }));

  const row = await rowOf('Home automation');
  expect(within(row).getByText('None')).toBeInTheDocument();
  expect(within(row).queryByText('All')).not.toBeInTheDocument();
});

test('with no token the card says what one is for', async () => {
  renderApi({});

  expect(await screen.findByText('No token yet')).toBeInTheDocument();
  expect(
    screen.getByText('Make one for a program that reads events or switches the mode.'),
  ).toBeInTheDocument();
});

test('tokens that cannot be read say so, never that there are none, and are read again on request', async () => {
  const user = userEvent.setup();
  let down = true;
  renderApi(undefined, (fetch) => (input, init) => {
    if (down && input.endsWith('/access-tokens')) return Promise.reject(new TypeError('down'));
    return fetch(input, init);
  });

  expect(await screen.findByText('The tokens could not be read')).toBeInTheDocument();
  expect(screen.queryByText('No token yet')).not.toBeInTheDocument();

  down = false;
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await rowOf('Home automation')).toBeInTheDocument();
});

test('a press on a token opens its panel, which says it whole', async () => {
  renderApi();

  const panel = await openPanel('Gate opener');

  expect(factOf(panel, 'It may')).toBe('Read cameras and events, Images, Names');
  expect(factOf(panel, 'Cameras')).toBe('Gate');
  expect(factOf(panel, 'Expires')).toBe(formatDate(Date.now() + 9 * DAY_MS));
  expect(factOf(panel, 'Refused')).toBe('See the mode, yesterday');
  expect(factOf(panel, 'Made')).toMatch(/ by Admin$/);
  for (const action of ['Extend', 'Revoke']) {
    expect(within(panel).getByRole('button', { name: action })).toBeEnabled();
  }
  expect(within(panel).getByRole('link', { name: 'Activity' })).toBeInTheDocument();
});

test('a token that was refused nothing has no word of it', async () => {
  renderApi();
  expect(factOf(await openPanel('Home automation'), 'Refused')).toBeNull();
});

test('Activity leads to what this token did in the audit log', async () => {
  const { api } = renderApi();
  const panel = await openPanel('Home automation');
  const [automation] = await api.listAccessTokens();

  expect(within(panel).getByRole('link', { name: 'Activity' })).toHaveAttribute(
    'href',
    `#/logs/audit?user=${automation?.id ?? ''}`,
  );
});

test('a token with no end is not offered a later one', async () => {
  renderApi();
  const panel = await openPanel('Door keypad');

  expect(within(panel).getByRole('button', { name: 'Revoke' })).toBeInTheDocument();
  expect(within(panel).queryByRole('button', { name: 'Extend' })).not.toBeInTheDocument();
});

test('an expired token is extended: the dialog says the new end first, closes, and the row follows', async () => {
  const user = userEvent.setup();
  const { sent } = renderApi();
  const panel = await openPanel('Old dashboard', user);

  await user.click(within(panel).getByRole('button', { name: 'Extend' }));
  const dialog = screen.getByRole('dialog', { name: 'Extend Old dashboard' });
  expect(within(dialog).getByRole('radio', { name: '1 year' })).toBeChecked();
  expect(dialog).toHaveTextContent(`New expiry: ${formatDate(Date.now() + 365 * DAY_MS)}.`);
  await user.click(within(dialog).getByRole('radio', { name: '30 days' }));
  expect(dialog).toHaveTextContent(`New expiry: ${formatDate(Date.now() + 30 * DAY_MS)}.`);
  await user.click(within(dialog).getByRole('button', { name: 'Extend' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(sent.find((one) => one.method === 'PUT')?.body).toBe('{"expiresInDays":30}');
  expect(within(await rowOf('Old dashboard')).queryByText('Expired')).not.toBeInTheDocument();
});

test('an extension that is refused stays open, the refusal on its button', async () => {
  const user = userEvent.setup();
  renderApi(
    undefined,
    (fetch) => (input, init) =>
      init?.method === 'PUT' ? Promise.reject(new TypeError('down')) : fetch(input, init),
  );
  const panel = await openPanel('Gate opener', user);
  await user.click(within(panel).getByRole('button', { name: 'Extend' }));
  const dialog = screen.getByRole('dialog', { name: 'Extend Gate opener' });

  await user.click(within(dialog).getByRole('button', { name: 'Extend' }));

  await waitFor(() => {
    expect(within(dialog).getByRole('button', { name: 'Extend' })).toHaveAccessibleDescription();
  });
});

test('Revoke names the token and asks; then the token and its panel are gone', async () => {
  const user = userEvent.setup();
  const { sent } = renderApi();
  const panel = await openPanel('Gate opener', user);

  await user.click(within(panel).getByRole('button', { name: 'Revoke' }));
  const ask = screen.getByRole('dialog', { name: 'Revoke Gate opener?' });
  expect(ask).toHaveTextContent(
    'The program using it is cut off within 5 seconds. This cannot be undone.',
  );
  expect(sent.some((one) => one.method === 'DELETE')).toBe(false);

  await user.click(within(ask).getByRole('button', { name: 'Revoke' }));
  await waitFor(() => {
    expect(screen.queryByText('Gate opener')).not.toBeInTheDocument();
  });
  expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  expect(await rowOf('Home automation')).toBeInTheDocument();
});

test('a program is given the address, the docs and the OpenAPI file', async () => {
  renderApi();
  const card = await screen.findByRole('region', { name: 'For programs' });

  expect(card).toHaveTextContent(new URL('api/integration/v1', document.baseURI).href);
  expect(within(card).getByRole('button', { name: 'Copy address' })).toBeInTheDocument();
  expect(within(card).getByRole('link', { name: 'Read the docs' })).toHaveAttribute(
    'href',
    'https://homosanians.github.io/bullseye/api/',
  );
  const file = within(card).getByRole('link', { name: 'Download the OpenAPI file' });
  expect(file).toHaveAttribute('href', 'api/v1/access-tokens/openapi.json');
  expect(file).toHaveAttribute('download');
});

test('anyone but an administrator has no such section, by its address either', async () => {
  const { sent } = renderApi({ as: 'view' });
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 50));
  });

  expect(within(menu).queryByRole('link', { name: 'API' })).not.toBeInTheDocument();
  expect(screen.queryByText('Access tokens')).not.toBeInTheDocument();
  expect(sent.some((one) => one.url.includes('access-tokens'))).toBe(false);
});

test('on a phone the list keeps the name and the end, and the panel says the rest', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.startsWith('(max-width'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  const user = userEvent.setup();
  renderApi();

  const headers = within(await table()).getAllByRole('columnheader');
  expect(headers.map((header) => header.textContent)).toEqual(['Name', 'Expires']);
  await user.click(within(await table()).getByRole('button', { name: /^Gate opener/ }));
  const panel = await screen.findByRole('dialog', { name: 'Gate opener' });
  expect(factOf(panel, 'Cameras')).toBe('Gate');
});
