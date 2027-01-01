import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { PERMISSIONS, type Me } from '../api/types';
import { App } from '../App';

/*
 * Settings and Preferences split: Settings holds only what changes Bullseye for
 * everyone, an admin's; Preferences, opened from the avatar (More on a phone), holds what follows one
 * person (Account, saved to the account) and what this browser keeps (This device, applied at once).
 */

const ADMIN: Me = {
  id: 'you',
  name: 'Admin',
  email: null,
  level: 'full',
  permissions: [...PERMISSIONS],
  isAdmin: true,
  mustChangePassword: false,
};

const VIEWER: Me = {
  ...ADMIN,
  id: 'usera',
  name: 'Person A',
  isAdmin: false,
  level: 'viewOnly',
  permissions: ['live', 'playback', 'playbackDownload', 'talk'],
};

function viewportWidth(width: number) {
  vi.stubGlobal('matchMedia', (query: string) => {
    const max = /max-width:\s*(\d+)px/.exec(query);
    return {
      matches: max ? width <= Number(max[1]) : false,
      media: query,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    };
  });
}

/** Every call the app made, as `METHOD route` with its body. */
interface Call {
  route: string;
  body: unknown;
}

function counting(fetch: Fetch, calls: Call[]): Fetch {
  return (input, init) => {
    const route = `${init?.method ?? 'GET'} ${input.replace(/^api\/v1\//, '').split('?')[0] ?? ''}`;
    calls.push({
      route,
      body: typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
    });
    return fetch(input, init);
  };
}

function renderApp(me: Me, fetch: Fetch) {
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <App session={{ state: 'signedIn', userName: me.name, me }} />
    </ApiContext>,
  );
}

beforeEach(() => {
  viewportWidth(1440);
  window.localStorage.clear();
  document.documentElement.removeAttribute('data-theme');
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.location.hash = '';
  window.localStorage.clear();
  document.documentElement.removeAttribute('data-theme');
});

test('a user who is not an admin has no Settings: the rail has none, and its old address opens Preferences', async () => {
  window.location.hash = '#/settings/general';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);

  const rail = screen.getByRole('navigation', { name: 'Main' });
  expect(within(rail).queryByRole('link', { name: 'Settings' })).toBeNull();
  await waitFor(() => {
    expect(window.location.hash).toBe('#/preferences');
  });
  expect(await screen.findByRole('heading', { name: 'Preferences', level: 2 })).toBeVisible();
  // Old links to the moved notification cards land there too.
  act(() => {
    window.location.hash = '#/settings/notifications';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
  await waitFor(() => {
    expect(window.location.hash).toBe('#/preferences');
  });
});

test('the avatar menu names the person and their role, then Preferences, Change password and Sign out', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/devices';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);

  // By keyboard: until PR 561 scopes the test styles, another module's unscoped `.end` sets
  // pointer-events none on the top bar's end in jsdom (a browser has no such collision).
  screen.getByRole('button', { name: 'Signed in as Person A' }).focus();
  await user.keyboard('{Enter}');
  const menu = screen.getByRole('menu', { name: 'Account' });
  expect(within(menu).getByText('Person A')).toBeVisible();
  expect(within(menu).getByText('View only')).toBeVisible();
  expect(
    within(menu)
      .getAllByRole('menuitem')
      .map((item) => item.textContent),
  ).toEqual(['Preferences', 'Change password', 'Sign out']);
  expect(within(menu).getByRole('menuitem', { name: 'Preferences' })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(window.location.hash).toBe('#/preferences');
});

test('General keeps the live view, said once to apply to everyone, and no longer has the theme or Talk', async () => {
  window.location.hash = '#/settings/general';
  renderApp(ADMIN, createMockControlPlane().fetch);

  const liveView = await screen.findByRole('region', { name: 'Live view' });
  expect(within(liveView).getByText('Applies to everyone on this server')).toBeVisible();
  expect(within(liveView).getByRole('switch', { name: 'Dim while catching up' })).toBeVisible();
  expect(
    within(liveView).getByRole('switch', { name: 'Thumbnails follow playback' }),
  ).toBeVisible();
  expect(screen.queryByRole('radiogroup', { name: 'Theme' })).toBeNull();
  expect(screen.queryByRole('region', { name: 'Talk' })).toBeNull();
});

test('Notifications keeps only the server cards: the personal ones are gone from Settings', async () => {
  window.location.hash = '#/settings/notifications';
  renderApp(ADMIN, createMockControlPlane().fetch);

  expect(await screen.findByRole('region', { name: 'Mail server' })).toBeVisible();
  expect(screen.queryByRole('region', { name: 'This device' })).toBeNull();
  expect(screen.queryByRole('region', { name: 'Your devices' })).toBeNull();
  expect(screen.queryByText('E-mail notices go to')).toBeNull();
  expect(screen.queryByText('E-mail address')).toBeNull();
  expect(screen.queryByText('Quiet hours')).toBeNull();
  expect(screen.queryByText('Pause until')).toBeNull();
});

test('Preferences has every moved row: Account first, then This device', async () => {
  window.location.hash = '#/preferences';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);

  const account = await screen.findByRole('region', { name: 'Account' });
  expect(within(account).getByText('Saved to your account')).toBeVisible();
  expect(await within(account).findByRole('radiogroup', { name: 'Theme' })).toBeVisible();
  expect(within(account).getByRole('combobox', { name: 'Language' })).toBeDisabled();
  expect(await within(account).findByText('Channels')).toBeVisible();
  expect(within(account).getByRole('textbox', { name: 'E-mail address' })).toBeVisible();
  expect(within(account).getByRole('switch', { name: 'Quiet hours' })).toBeVisible();
  expect(within(account).getByRole('combobox', { name: 'Pause until' })).toBeVisible();
  expect(within(account).getByRole('region', { name: 'Your devices' })).toBeVisible();

  const device = screen.getByRole('region', { name: 'This device' });
  expect(within(device).getByText('Saved on this device only')).toBeVisible();
  expect(within(device).getByText('Push notifications')).toBeVisible();
  expect(within(device).getByRole('region', { name: 'Talk' })).toBeVisible();
  expect(within(device).getByRole('slider', { name: 'Volume' })).toBeVisible();
  expect(within(device).getByRole('radiogroup', { name: 'Columns' })).toBeVisible();
  expect(within(device).getByRole('switch', { name: 'Keep streams open' })).toBeVisible();
  expect(within(device).getByRole('combobox', { name: 'Step size' })).toBeVisible();
});

test('This device rows apply at once: the page has no Save', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/preferences';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);

  const device = await screen.findByRole('region', { name: 'This device' });
  await user.click(within(device).getByRole('switch', { name: 'Keep streams open' }));
  expect(window.localStorage.getItem('bullseye.keepSubOpen')).toBe('1');
  await user.click(within(device).getByRole('radio', { name: '3' }));
  expect(window.localStorage.getItem('bullseye.liveColumns')).toBe('3');
  // The same switch as View options' on the grid, on at first.
  const events = within(device).getByRole('switch', { name: 'Events open their camera' });
  expect(events).toBeChecked();
  await user.click(events);
  expect(window.localStorage.getItem('bullseye.liveEventsOpenCamera')).toBe('0');
  expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
});

test("the theme moves to the account once: the browser's choice is saved on first load, then the account's wins", async () => {
  const box = createMockControlPlane(Date.now(), { as: 'view' });
  const calls: Call[] = [];
  window.localStorage.setItem('bullseye.theme', 'dark');
  window.location.hash = '#/devices';
  const first = renderApp(VIEWER, counting(box.fetch, calls));

  await waitFor(() => {
    expect(calls.filter((call) => call.route === 'PUT me/preferences')).toHaveLength(1);
  });
  expect(calls.find((call) => call.route === 'PUT me/preferences')?.body).toEqual({
    theme: 'dark',
  });
  first.unmount();

  // Another browser of the same person, set to light: the account's dark wins, and nothing is saved.
  window.localStorage.setItem('bullseye.theme', 'light');
  calls.length = 0;
  renderApp(VIEWER, counting(box.fetch, calls));
  await waitFor(() => {
    expect(document.documentElement.getAttribute('data-theme')).toBe('dark');
  });
  expect(calls.filter((call) => call.route === 'PUT me/preferences')).toHaveLength(0);
});

test('the top bar theme button saves to the account too', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { as: 'view' });
  const calls: Call[] = [];
  window.location.hash = '#/devices';
  renderApp(VIEWER, counting(box.fetch, calls));
  // The first load saves the browser's choice (System) once.
  await waitFor(() => {
    expect(calls.filter((call) => call.route === 'PUT me/preferences')).toHaveLength(1);
  });

  // By keyboard, for the reason the avatar menu's test gives (PR 561).
  screen.getByRole('button', { name: 'Theme: System' }).focus();
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(screen.getByRole('menuitemradio', { name: 'System' })).toHaveFocus();
  });
  await user.keyboard('{ArrowDown}{Enter}');

  await waitFor(() => {
    expect(calls.filter((call) => call.route === 'PUT me/preferences').at(-1)?.body).toEqual({
      theme: 'light',
    });
  });
});

// ---------- Review of PR 569 ----------

test('on a phone, Channels, Talk and Your devices are one row each, opening a sheet, as in the mockup', async () => {
  viewportWidth(390);
  const user = userEvent.setup();
  window.location.hash = '#/preferences';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);

  const account = await screen.findByRole('region', { name: 'Account' });
  const channels = await within(account).findByRole('button', { name: /^Channels/ });
  expect(channels).toHaveTextContent('Push, e-mail');
  // The grid is in the sheet, not on the page.
  expect(screen.queryByRole('table', { name: 'Channels' })).toBeNull();
  expect(within(account).getByRole('button', { name: /^Your devices/ })).toHaveTextContent('0');
  expect(within(account).queryByText('No device gets push yet')).toBeNull();

  const device = screen.getByRole('region', { name: 'This device' });
  expect(within(device).getByRole('button', { name: /^Talk/ })).toHaveTextContent(
    'Noise suppression',
  );
  expect(within(device).queryByRole('switch', { name: 'Echo cancellation' })).toBeNull();

  await user.click(channels);
  expect(await screen.findByRole('table', { name: 'Channels' })).toBeVisible();
});

test('the levels and what notifies you are said behind an (i), not as lines on the page', async () => {
  window.location.hash = '#/preferences';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);

  await screen.findByRole('table', { name: 'Channels' });
  // Behind an (i): its tip is in the page but not shown until asked.
  for (const words of [
    /Held back in quiet hours and while paused/,
    /What notifies you is chosen/,
  ]) {
    for (const found of screen.queryAllByText(words)) expect(found).not.toBeVisible();
  }
});

test('a theme the account refuses is tried again, then marked on the Theme control', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { as: 'view' });
  const calls: Call[] = [];
  const refusing: Fetch = (input, init) =>
    (init?.method ?? 'GET') === 'PUT' && input.endsWith('me/preferences')
      ? Promise.resolve(
          new Response(JSON.stringify({ status: 500, title: 'Server error' }), {
            status: 500,
            headers: { 'content-type': 'application/problem+json' },
          }),
        )
      : box.fetch(input, init);
  window.location.hash = '#/preferences';
  renderApp(VIEWER, counting(refusing, calls));
  const theme = await screen.findByRole('radiogroup', { name: 'Theme' });
  calls.length = 0;

  await user.click(within(theme).getByRole('radio', { name: 'Light' }));

  await waitFor(
    () => {
      expect(
        calls.filter((call) => call.route === 'PUT me/preferences').length,
      ).toBeGreaterThanOrEqual(2);
      expect(
        theme.closest('[data-save-failed]') ?? theme.querySelector('[data-save-failed]'),
      ).not.toBeNull();
    },
    { timeout: 5000 },
  );
});

test('the account theme in the session applies before the first paint, without waiting for preferences', () => {
  const never: Fetch = (input, init) =>
    input.endsWith('me/preferences')
      ? new Promise<Response>(() => undefined)
      : createMockControlPlane(Date.now(), { as: 'view' }).fetch(input, init);
  window.location.hash = '#/devices';
  renderApp({ ...VIEWER, theme: 'dark' }, never);

  expect(document.documentElement.getAttribute('data-theme')).toBe('dark');
});

test('on a shared browser, the next person does not take the theme of the one before', async () => {
  window.localStorage.setItem('bullseye.theme', 'dark');
  window.location.hash = '#/devices';
  const first = renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);
  await waitFor(() => {
    expect(document.documentElement.getAttribute('data-theme')).toBe('dark');
  });
  first.unmount();

  // Another person, whose account has no theme yet, signs in on the same browser.
  const calls: Call[] = [];
  renderApp(ADMIN, counting(createMockControlPlane().fetch, calls));
  await waitFor(() => {
    expect(calls.find((call) => call.route === 'PUT me/preferences')?.body).toEqual({
      theme: 'system',
    });
  });
  expect(document.documentElement.getAttribute('data-theme')).toBeNull();
});

test('while the signed-in user is not known yet, a Settings address shows no Not found', () => {
  window.location.hash = '#/settings/general';
  render(
    <ApiContext
      value={createApiClient({ fetch: createMockControlPlane(Date.now(), { as: 'view' }).fetch })}
    >
      <App session={{ state: 'signedIn', userName: 'Person A', me: null }} />
    </ApiContext>,
  );

  expect(screen.queryByText('Page not found')).toBeNull();
});

test('the address of This device lands on its push, with the focus on the heading', async () => {
  window.location.hash = '#/preferences/device';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);
  const heading = await screen.findByRole('heading', { name: 'This device', level: 2 });
  await waitFor(() => {
    expect(heading).toHaveFocus();
  });
  const section = screen.getByRole('region', { name: 'This device' });
  expect(within(section).getByText('Push notifications')).toBeVisible();
});

test('Preferences on its own moves no focus to a part of it', async () => {
  window.location.hash = '#/preferences';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);
  expect(await screen.findByRole('heading', { name: 'This device', level: 2 })).not.toHaveFocus();
});

test('only the heading that is landed on can take the focus', async () => {
  window.location.hash = '#/preferences';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);
  const landed = await screen.findByRole('heading', { name: 'This device', level: 2 });
  const others = screen
    .getAllByRole('heading', { level: 2 })
    .filter((one) => one !== landed && one.hasAttribute('tabindex'));
  expect(landed).toHaveAttribute('tabindex', '-1');
  expect(others).toEqual([]);
});

test('the landing is kept as the cards grow, until the person scrolls', async () => {
  const sizes: { grew: () => void; stopped: boolean }[] = [];
  vi.stubGlobal(
    'ResizeObserver',
    class {
      private readonly own: { grew: () => void; stopped: boolean };
      constructor(grew: () => void) {
        this.own = { grew, stopped: false };
      }
      observe(what: Element) {
        if (what.contains(document.activeElement) && what.matches('div')) sizes.push(this.own);
      }
      unobserve() {
        return undefined;
      }
      disconnect() {
        this.own.stopped = true;
      }
    },
  );
  window.location.hash = '#/preferences/device';
  renderApp(VIEWER, createMockControlPlane(Date.now(), { as: 'view' }).fetch);
  const heading = await screen.findByRole('heading', { name: 'This device', level: 2 });
  await waitFor(() => {
    expect(heading).toHaveFocus();
  });
  const landing = sizes.at(-1);
  if (landing === undefined) throw new Error('nothing keeps the landing');
  expect(landing.stopped).toBe(false);

  fireEvent.wheel(heading);

  expect(landing.stopped).toBe(true);
});
