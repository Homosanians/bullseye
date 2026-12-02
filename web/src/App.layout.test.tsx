import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from './api/client';
import { ApiContext } from './api/context';
import { createMockControlPlane } from './api/mock';
import { App } from './App';

/** A window of this width, as far as the media queries on width go. */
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

function renderApp(onSignOut = () => undefined) {
  return render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <App onSignOut={onSignOut} />
    </ApiContext>,
  );
}

beforeEach(() => {
  window.location.hash = '#/devices';
});

afterEach(() => {
  vi.unstubAllGlobals();
});

test('events is second in the rail and on the phone bar', async () => {
  // E-R1: Live, Events, Recordings, Devices, Cases (Automations joins in Phase 3).
  viewportWidth(1280);
  const wide = renderApp();
  expect(
    within(screen.getByRole('navigation', { name: 'Main' }))
      .getAllByRole('link')
      .map((link) => link.getAttribute('aria-label'))
      .slice(0, 5),
  ).toEqual(['Live', 'Events', 'Recordings', 'Devices', 'Cases']);
  wide.unmount();

  // Under 600 px the navigation is a bottom bar of three areas and More, not the rail. An old
  // Alerts address opens Events (E-R1).
  window.location.hash = '#/alerts';
  viewportWidth(390);
  renderApp();

  const nav = screen.getByRole('navigation', { name: 'Main' });
  expect(
    within(nav)
      .getAllByRole('link')
      .map((link) => link.getAttribute('aria-label')),
  ).toEqual(['Live', 'Events', 'Recordings', 'Devices']);
  expect(within(nav).getByRole('button', { name: 'More' })).toBeInTheDocument();
  expect(within(nav).getByRole('link', { name: 'Events' })).toHaveAttribute('aria-current', 'page');
  // The page names the list it opened on: the one chosen last, Detections before any (once its
  // code has loaded: screens/areas.ts).
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=detections');
  });
  // One navigation only, and the top bar keeps to the title and the health indicator.
  expect(screen.getAllByRole('navigation')).toHaveLength(1);
  expect(within(screen.getByRole('banner')).getByText('Events')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Theme: System' })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Signed in as Admin' })).not.toBeInTheDocument();
  expect(await screen.findByRole('button', { name: /System health/ })).toBeInTheDocument();
});

test('on a phone More lists Cases, Settings, Logs and System, the account and Sign out', async () => {
  viewportWidth(390);
  const user = userEvent.setup();
  const signedOut = vi.fn();
  renderApp(signedOut);

  await user.click(screen.getByRole('button', { name: 'More' }));

  const sheet = screen.getByRole('dialog', { name: 'More' });
  expect(
    within(sheet)
      .getAllByRole('link')
      .map((link) => link.textContent),
  ).toEqual(['Cases', 'Settings', 'Logs', 'System', 'Preferences']);
  // Who is signed in and their role, then Preferences, Change password and Sign out (2026-12-02).
  expect(within(sheet).getByText('Admin')).toBeInTheDocument();
  expect(within(sheet).getByText('Administrator')).toBeInTheDocument();
  expect(within(sheet).getByRole('link', { name: 'Preferences' })).toHaveAttribute(
    'href',
    '#/preferences',
  );
  expect(within(sheet).getByRole('button', { name: 'Theme: System' })).toBeInTheDocument();
  // Armed was removed; filters and their rules do its job.
  expect(within(sheet).queryByRole('switch', { name: 'Armed' })).toBeNull();
  await user.click(within(sheet).getByRole('button', { name: 'Sign out' }));
  expect(signedOut).toHaveBeenCalledOnce();
});

test('the bottom bar steps aside while a video is fullscreen, and returns after', () => {
  viewportWidth(390);
  renderApp();
  expect(screen.getByRole('navigation', { name: 'Main' })).toBeInTheDocument();

  Object.defineProperty(document, 'fullscreenElement', {
    configurable: true,
    value: document.body,
  });
  act(() => {
    document.dispatchEvent(new Event('fullscreenchange'));
  });
  expect(screen.queryByRole('navigation', { name: 'Main' })).not.toBeInTheDocument();

  Object.defineProperty(document, 'fullscreenElement', { configurable: true, value: null });
  act(() => {
    document.dispatchEvent(new Event('fullscreenchange'));
  });
  expect(screen.getByRole('navigation', { name: 'Main' })).toBeInTheDocument();
});

test('on a phone, an area that More holds makes More the current place', () => {
  viewportWidth(390);
  window.location.hash = '#/settings';
  renderApp();

  expect(screen.getByRole('button', { name: 'More' })).toHaveAttribute('data-active');
  expect(screen.getByRole('button', { name: 'More' })).toHaveAttribute('aria-current', 'true');
});

test('at 1024 px and up the navigation is the icon rail, with the theme and account in the top bar', async () => {
  viewportWidth(1280);
  renderApp();

  const rail = screen.getByRole('navigation', { name: 'Main' });
  expect(within(rail).getAllByRole('link')).toHaveLength(8);
  expect(within(rail).queryByRole('button', { name: 'More' })).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Theme: System' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Signed in as Admin' })).toBeInTheDocument();
  expect(within(screen.getByRole('banner')).getByText('Home')).toBeInTheDocument();
  // Armed was removed.
  await Promise.resolve();
  expect(within(screen.getByRole('banner')).queryByRole('switch', { name: 'Armed' })).toBeNull();
  expect(within(screen.getByRole('banner')).queryByText(/armed/i)).toBeNull();
});

test('on a tablet the navigation is still the rail, its names tooltips', () => {
  viewportWidth(768);
  renderApp();

  const rail = screen.getByRole('navigation', { name: 'Main' });
  expect(within(rail).getAllByRole('link')).toHaveLength(8);
  expect(within(rail).getByRole('link', { name: 'Live' })).toHaveAttribute('title', 'Live');
});

test('the one-camera view in Playback makes Recordings the current item, and Live the view live', async () => {
  viewportWidth(1280);
  window.location.hash = '#/live/cam1?at=1700000000000';
  renderApp();

  const rail = screen.getByRole('navigation', { name: 'Main' });
  expect(within(rail).getByRole('link', { name: 'Recordings' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  // The page is titled as the place it is: Recordings.
  expect(document.title).toBe('Recordings – Bullseye');
  expect(within(rail).getByRole('link', { name: 'Live' })).not.toHaveAttribute('aria-current');

  act(() => {
    window.location.hash = '#/live/cam1';
  });
  await waitFor(() => {
    expect(within(rail).getByRole('link', { name: 'Live' })).toHaveAttribute(
      'aria-current',
      'page',
    );
  });
  expect(document.title).toBe('Live – Bullseye');
  expect(within(rail).getByRole('link', { name: 'Recordings' })).not.toHaveAttribute(
    'aria-current',
  );

  act(() => {
    window.location.hash = '#/live/cam1?at=1700000000000';
  });
  await waitFor(() => {
    expect(within(rail).getByRole('link', { name: 'Recordings' })).toHaveAttribute(
      'aria-current',
      'page',
    );
  });
});

test('the grid in Playback makes Recordings the current item, and the grid live makes it Live', async () => {
  viewportWidth(1280);
  window.location.hash = '#/live?at=1700000000000';
  renderApp();

  const rail = screen.getByRole('navigation', { name: 'Main' });
  expect(within(rail).getByRole('link', { name: 'Recordings' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  expect(within(rail).getByRole('link', { name: 'Live' })).not.toHaveAttribute('aria-current');

  act(() => {
    window.location.hash = '#/live';
  });
  await waitFor(() => {
    expect(within(rail).getByRole('link', { name: 'Live' })).toHaveAttribute(
      'aria-current',
      'page',
    );
  });
  expect(within(rail).getByRole('link', { name: 'Recordings' })).not.toHaveAttribute(
    'aria-current',
  );
});

test('on a phone the bottom bar follows the mode the same way', async () => {
  viewportWidth(390);
  window.location.hash = '#/live/cam1?at=1700000000000';
  renderApp();

  const nav = screen.getByRole('navigation', { name: 'Main' });
  expect(within(nav).getByRole('link', { name: 'Recordings' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  expect(within(nav).getByRole('link', { name: 'Live' })).not.toHaveAttribute('aria-current');
  act(() => {
    window.location.hash = '#/live/cam1';
  });
  await waitFor(() => {
    expect(within(nav).getByRole('link', { name: 'Live' })).toHaveAttribute('aria-current', 'page');
  });
});

test('the top bar keeps its height with filled slots', () => {
  // A screen that fills nothing leaves both slots empty, so the bar is its three cells as ever;
  // a filled slot lives inside the bar (Shell.test.tsx), never as a row of the shell's grid.
  for (const width of [390, 1280]) {
    viewportWidth(width);
    const { unmount } = renderApp();

    const bar = screen.getByRole('banner');
    expect(bar.children).toHaveLength(3);
    expect(bar.querySelector('[class*="startSlot"]')).toBeEmptyDOMElement();
    expect(bar.querySelector('[class*="endSlot"]')).toBeEmptyDOMElement();
    unmount();
  }
});

test('the old rules link opens the Events page', async () => {
  viewportWidth(1280);
  window.location.hash = '#/rules';
  renderApp();

  expect(screen.getByRole('link', { name: 'Events' })).toHaveAttribute('aria-current', 'page');
  // The Rules tab is gone: its address opens the list chosen last; a rule, its filter.
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=detections');
  });
  expect(screen.queryByRole('link', { name: 'Rules' })).not.toBeInTheDocument();
});

test('a module that is off has no rail entry and its address is Page not found; an unbuilt area is never shown and its address opens Live', async () => {
  // The spec: a module's UI exists only when it is on and built. The plates module is
  // off in the mock: its address is a page that is not there. Automations comes in Phase 3.
  viewportWidth(1280);
  window.location.hash = '#/plates';
  const first = renderApp();
  expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  const rail = screen.getByRole('navigation', { name: 'Main' });
  expect(within(rail).queryByRole('link', { name: 'Plates' })).not.toBeInTheDocument();
  expect(within(rail).queryByRole('link', { name: 'Automations' })).not.toBeInTheDocument();
  expect(screen.queryByText(/not built yet/)).not.toBeInTheDocument();
  first.unmount();

  window.location.hash = '#/automations';
  renderApp();
  expect(await screen.findByRole('link', { name: 'Live' })).toHaveAttribute('aria-current', 'page');
});
