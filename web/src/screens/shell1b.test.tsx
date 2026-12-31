import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { MOCK_USER_PASSWORD } from '../api/mockPhase1b';
import { MOCK_ADMIN_PASSWORD, createMockControlPlane, type MockControlPlane } from '../api/mock';
import { App } from '../App';
import { Root } from '../Root';
import { LiveSocketContext } from '../video/context';
import { createMockLiveSocket } from '../video/mockLive';
import { sessionLost } from '../api/sessionLost';
import { SessionGate } from './SessionGate';

/*
 * The shell: what the signed-in user (`Session.me`) is shown, the public addresses, the
 * forced password change. The mocked box signs in as `you` (an administrator) or, with `as: 'live'`,
 * as `ben`, a live-only user.
 */

beforeEach(() => {
  window.location.hash = '#/live';
});

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

interface Rendered {
  box: MockControlPlane;
  /** Every request sent, as `METHOD url`. */
  requests: string[];
}

function renderShell({
  as,
  hash = '#/live',
  mustChange = false,
  signedOut = false,
  intercept,
}: {
  as?: 'live';
  hash?: string;
  mustChange?: boolean;
  signedOut?: boolean;
  /** Answers a request itself instead of the mocked box. */
  intercept?: (method: string, url: string) => Response | undefined;
} = {}): Rendered {
  const box = createMockControlPlane(Date.now(), as ? { as } : {});
  if (mustChange) box.requirePasswordChange(as ? 'ben' : 'you');
  if (signedOut) box.signOut();
  const requests: string[] = [];
  const fetch: Fetch = (input, init) => {
    requests.push(`${init?.method ?? 'GET'} ${input}`);
    const own = intercept?.(init?.method ?? 'GET', input);
    if (own) return Promise.resolve(own);
    return box.fetch(input, init);
  };
  window.location.hash = hash;
  render(
    <ApiContext
      value={createApiClient({
        fetch,
        onSessionLost: () => {
          sessionLost.raise();
        },
      })}
    >
      <LiveSocketContext value={createMockLiveSocket}>
        <Root>
          <SessionGate>
            {(session, signOut) => <App session={session} onSignOut={signOut} />}
          </SessionGate>
        </Root>
      </LiveSocketContext>
    </ApiContext>,
  );
  return { box, requests };
}

const rail = () => screen.findByRole('navigation', { name: 'Main' });
const names = (links: HTMLElement[]) =>
  links.map((link) => link.getAttribute('aria-label') ?? link.textContent);

test('a live-only user sees no timeline, cases, settings or logs in the rail, and System for its codecs', async () => {
  renderShell({ as: 'live' });

  const links = names(within(await rail()).getAllByRole('link'));

  // Settings is an administrator's: this user's own settings are in Preferences.
  expect(links).toEqual(['Live', 'Events', 'Devices', 'System']);
});

test('an administrator sees every area in the rail, Cases after Devices', async () => {
  renderShell();

  const links = names(within(await rail()).getAllByRole('link'));

  expect(links).toEqual([
    'Live',
    'Events',
    'Recordings',
    'Devices',
    'Cases',
    'Settings',
    'Logs',
    'System',
  ]);
});

test('a live-only user who types the timeline address gets the not-found page', async () => {
  renderShell({ as: 'live', hash: '#/timeline' });

  expect(await screen.findByRole('heading', { level: 1, name: 'Not found' })).toBeInTheDocument();
  expect(screen.getByText('Page not found')).toBeInTheDocument();
  // The same for the other areas this user may not open.
  for (const hash of ['#/cases', '#/logs']) {
    window.location.hash = hash;
    await waitFor(() => {
      expect(screen.getByText('Page not found')).toBeInTheDocument();
    });
  }
  expect(screen.queryByRole('slider', { name: 'Time on the scale' })).not.toBeInTheDocument();
});

test('an administrator opens Cases, which lists the cases', async () => {
  renderShell({ hash: '#/cases' });

  expect(await screen.findByRole('link', { name: 'Shed break-in' })).toBeInTheDocument();
});

test('a live-only user who opens the settings address gets Preferences, with no settings menu', async () => {
  renderShell({ as: 'live', hash: '#/settings' });

  expect(await screen.findByRole('heading', { name: 'Preferences', level: 2 })).toBeVisible();
  expect(window.location.hash).toBe('#/preferences');
  expect(screen.queryByRole('navigation', { name: 'Settings' })).not.toBeInTheDocument();
});

test('a live-only user who types an administrator section gets Preferences', async () => {
  renderShell({ as: 'live', hash: '#/settings/system' });

  expect(await screen.findByRole('heading', { name: 'Preferences', level: 2 })).toBeVisible();
  expect(window.location.hash).toBe('#/preferences');
  expect(screen.queryByRole('navigation', { name: 'Settings' })).not.toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'System health' })).not.toBeInTheDocument();
});

test('an admin sees every 1b section in settings; the ones not built yet say they come later', async () => {
  renderShell({ hash: '#/settings' });
  const user = userEvent.setup();

  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(
    within(menu)
      .getAllByRole('link')
      .map((link) => link.textContent),
  ).toEqual([
    'General',
    'Recording',
    'Storage & Retention',
    'Cameras',
    'Intelligence',
    'Events',
    'Time',
    'Notifications',
    'Modes',
    'Users & Access',
    'API',
    'Network',
    'Modules',
    'System',
    'System health',
  ]);
  await user.click(within(menu).getByRole('link', { name: 'Users & Access' }));
  expect(await screen.findByRole('button', { name: 'Add user' })).toBeInTheDocument();
  // The network page is built.
  await user.click(within(menu).getByRole('link', { name: 'Network' }));
  expect(await screen.findByRole('form', { name: 'Network' })).toBeInTheDocument();
});

test('a live-only user has no settings search, so no card of a section they cannot open', async () => {
  renderShell({ as: 'live', hash: '#/settings' });

  // The search lives in Settings, an administrator's: this user's settings address is Preferences.
  await screen.findByRole('heading', { name: 'Preferences', level: 2 });
  expect(screen.queryByRole('searchbox', { name: 'Search settings' })).not.toBeInTheDocument();
  expect(screen.queryByText(/Retention/, { selector: 'h2, h3' })).not.toBeInTheDocument();
  expect(screen.queryByRole('link', { name: /Storage & Retention/ })).not.toBeInTheDocument();
});

test('the dashboard hides the oldest-recording card from a user without playback', async () => {
  renderShell({ as: 'live' });

  const cards = await screen.findByRole('complementary', { name: 'System status' });
  // The storage card is there, so the cards have drawn; the oldest recording is not among them.
  await within(cards).findByRole('group', { name: /^Storage working/ });
  expect(within(cards).queryByText('Oldest recording')).not.toBeInTheDocument();
});

test('the dashboard shows the oldest-recording card to a user with playback', async () => {
  renderShell();

  const cards = await screen.findByRole('complementary', { name: 'System status' });
  expect(await within(cards).findByText('Oldest recording')).toBeInTheDocument();
});

test('the one-camera view of a live-only user has no time scroller and no playback controls', async () => {
  renderShell({ as: 'live' });
  const grid = await screen.findByRole('list', { name: 'Cameras' });
  const first = (await within(grid).findAllByRole('link')).find((link) =>
    link.getAttribute('href')?.startsWith('#/live/'),
  );
  if (!first) throw new Error('no camera link');
  // The camera's name leads to its live view, not to the timeline.
  expect(first.getAttribute('href')).toMatch(/^#\/live\//);
  // Even an address that asks for a past time shows the live picture.
  const id = first.getAttribute('href')?.replace('#/live/', '') ?? '';
  window.location.hash = `#/live/${id}?at=${Date.now() - 3_600_000}`;

  await waitFor(() => {
    expect(
      document.querySelector(`figure[data-device="${decodeURIComponent(id)}"]`),
    ).not.toBeNull();
  });
  expect(screen.queryByRole('slider', { name: 'Time on the scale' })).not.toBeInTheDocument();
  // The live controls (pause, quality, zoom) stay; the speed menu and the steps belong to Playback.
  expect(screen.queryByRole('button', { name: /^Playback speed/ })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Back to live' })).not.toBeInTheDocument();
});

test('a user who must change their password sees only the change-password screen', async () => {
  renderShell({ mustChange: true, hash: '#/devices' });

  expect(
    await screen.findByRole('heading', { level: 1, name: 'Change your password' }),
  ).toBeInTheDocument();
  expect(screen.queryByRole('navigation')).not.toBeInTheDocument();
  expect(screen.queryByRole('main')).not.toBeInTheDocument();
  // No Cancel: the change is not optional.
  expect(screen.queryByRole('button', { name: 'Cancel' })).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Sign out' })).toBeInTheDocument();
});

test('a 403 password-change-required during use brings up the forced change screen without a reload', async () => {
  const { box } = renderShell({ hash: '#/live' });
  await screen.findByRole('navigation', { name: 'Main' });

  // An administrator sets the password of this user: the next call is refused.
  box.requirePasswordChange('you');
  window.location.hash = '#/devices';

  expect(
    await screen.findByRole('heading', { level: 1, name: 'Change your password' }),
  ).toBeInTheDocument();
  expect(screen.queryByRole('navigation')).not.toBeInTheDocument();
});

test('the forced change takes the focus in its first field and, once made, shows the app', async () => {
  renderShell({ mustChange: true, hash: '#/devices' });
  const user = userEvent.setup();

  const current = await screen.findByLabelText('Current password');
  expect(current).toHaveFocus();
  await user.type(current, 'wrong-password-1');
  await user.type(screen.getByLabelText('New password'), 'a-new-password-1');
  await user.type(screen.getByLabelText('New password again'), 'a-new-password-1');
  await user.click(screen.getByRole('button', { name: 'Change password' }));
  expect(await screen.findByText('The current password is wrong.')).toBeInTheDocument();
  expect(screen.getByLabelText('Current password')).toHaveValue('');

  await user.type(screen.getByLabelText('Current password'), MOCK_ADMIN_PASSWORD);
  await user.type(screen.getByLabelText('New password'), 'a-new-password-1');
  await user.type(screen.getByLabelText('New password again'), 'a-new-password-1');
  await user.click(screen.getByRole('button', { name: 'Change password' }));

  expect(await screen.findByRole('navigation', { name: 'Main' })).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Change your password' })).not.toBeInTheDocument();
});

test('the change-password form puts the server’s refusal under the field and checks the repeat', async () => {
  renderShell({ mustChange: true, as: 'live' });
  const user = userEvent.setup();

  await user.type(await screen.findByLabelText('Current password'), MOCK_USER_PASSWORD);
  await user.type(screen.getByLabelText('New password'), 'short');
  await user.type(screen.getByLabelText('New password again'), 'different');
  await user.click(screen.getByRole('button', { name: 'Change password' }));
  expect(await screen.findByText('The two passwords differ.')).toBeInTheDocument();

  await user.clear(screen.getByLabelText('New password again'));
  await user.clear(screen.getByLabelText('New password'));
  await user.type(screen.getByLabelText('New password'), 'short');
  await user.type(screen.getByLabelText('New password again'), 'short');
  await user.click(screen.getByRole('button', { name: 'Change password' }));
  expect(await screen.findByText(/must have at least 10 characters/)).toBeInTheDocument();
});

test('too many tries at the password change says how long to wait and holds the button off', async () => {
  renderShell({
    mustChange: true,
    intercept: (method, url) =>
      method === 'PUT' && url.endsWith('session/password')
        ? new Response(
            JSON.stringify({
              type: 'urn:bullseye:problem:too-many-attempts',
              title: 'Too many attempts',
              status: 429,
            }),
            {
              status: 429,
              headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '30' },
            },
          )
        : undefined,
  });
  const user = userEvent.setup();

  await user.type(await screen.findByLabelText('Current password'), MOCK_ADMIN_PASSWORD);
  await user.type(screen.getByLabelText('New password'), 'a-new-password-1');
  await user.type(screen.getByLabelText('New password again'), 'a-new-password-1');
  await user.click(screen.getByRole('button', { name: 'Change password' }));

  expect(await screen.findByText('Too many tries; wait 30 seconds.')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Change password' })).toBeDisabled();
});

test('the user menu offers to change the password, in a dialog that Cancel closes', async () => {
  renderShell();
  const user = userEvent.setup();

  await user.click(await screen.findByRole('button', { name: /Signed in as/ }));
  await user.click(screen.getByRole('menuitem', { name: 'Change password' }));

  const dialog = await screen.findByRole('dialog', { name: 'Change password' });
  expect(within(dialog).getByLabelText('Current password')).toHaveFocus();
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('a share address shows the public page without signing in, and so does an invite address', async () => {
  const { requests } = renderShell({ signedOut: true, hash: '#/share/abc123' });

  expect(await screen.findByRole('region', { name: 'Shared case' })).toBeInTheDocument();
  // No sign-in form, no frame, no call.
  expect(screen.queryByRole('heading', { name: 'Sign in' })).not.toBeInTheDocument();
  expect(screen.queryByRole('navigation')).not.toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Skip to content' })).not.toBeInTheDocument();

  window.location.hash = '#/invite/def456';
  expect(await screen.findByRole('region', { name: 'Invitation' })).toBeInTheDocument();
  expect(screen.queryByRole('navigation')).not.toBeInTheDocument();
  // The invite page asks the box about its token, in a body; nothing else is asked.
  expect(requests).toEqual(['POST api/v1/invites/inspect']);
});

test('the token of a share address is never sent to the server in a path or query', async () => {
  const token = 'tok-8f3a9c1d2b7e';
  const { requests } = renderShell({ hash: `#/share/${token}` });
  await screen.findByRole('region', { name: 'Shared case' });

  // Into the app and back to the public page: whatever is asked, the token is not in it.
  window.location.hash = '#/live';
  await screen.findByRole('navigation', { name: 'Main' });
  window.location.hash = `#/invite/${token}`;
  await screen.findByRole('region', { name: 'Invitation' });

  expect(requests.length).toBeGreaterThan(0);
  expect(requests.filter((request) => request.includes(token))).toEqual([]);
});

test("a program's link to a token, opened signed out, is there after the sign-in and makes nothing until Create", async () => {
  const link = '#/settings/api?new=1&name=Porch%20light&rights=read,images';
  const { requests } = renderShell({ signedOut: true, hash: link });
  const user = userEvent.setup();
  const made = () => requests.filter((one) => one === 'POST api/v1/access-tokens').length;

  await user.type(await screen.findByLabelText('Username'), 'admin');
  await user.type(screen.getByLabelText('Password'), MOCK_ADMIN_PASSWORD);
  expect(window.location.hash).toBe(link);
  await user.click(screen.getByRole('button', { name: 'Sign in' }));

  const form = await screen.findByRole('dialog', { name: 'New token' }, { timeout: 20_000 });
  expect(within(form).getByRole('textbox', { name: 'Name' })).toHaveValue('Porch light');
  expect(within(form).getByRole('checkbox', { name: 'Images' })).toBeChecked();
  expect(within(form).getByRole('checkbox', { name: 'Names' })).not.toBeChecked();
  expect(window.location.hash).toBe('#/settings/api');
  expect(made()).toBe(0);

  await user.click(within(form).getByRole('button', { name: 'Create' }));
  await screen.findByRole('dialog', { name: 'Token for Porch light' });
  expect(made()).toBe(1);
});
