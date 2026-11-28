import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import {
  createMockControlPlane,
  MOCK_ONVIF_PASSWORD,
  MOCK_ONVIF_USERNAME,
  type MockControlPlane,
} from '../api/mock';
import { parseRoute } from '../navigation';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { Devices } from './Devices';

/*
 * The Devices screen with the mock, routed by the address as the shell routes it, and reading the
 * list again every `refreshMs`.
 */
function Routed({ refreshMs }: { refreshMs?: number }) {
  const hash = useSyncExternalStore(
    (onChange) => {
      window.addEventListener('hashchange', onChange);
      return () => {
        window.removeEventListener('hashchange', onChange);
      };
    },
    () => window.location.hash,
  );
  return <Devices path={parseRoute(hash).path} refreshMs={refreshMs} />;
}

function renderDevices(
  {
    box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' }),
    refreshMs,
  }: { box?: MockControlPlane; refreshMs?: number } = {},
  fetch: Fetch = box.fetch,
) {
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed refreshMs={refreshMs} />
    </ApiContext>,
  );
  return { box, ...view };
}

const table = () => screen.findByRole('table', { name: 'Devices' });
const rowNames = async () =>
  Array.from((await table()).querySelectorAll('button[data-row-select]')).map(
    (button) => button.textContent,
  );
const filters = () => screen.getByRole('region', { name: 'Device filters' });

beforeEach(() => {
  window.history.replaceState(null, '', '#/devices');
});

// ---------- Filters ----------

test('the filter column is a named region with a heading per group and counts', async () => {
  const { box } = renderDevices();
  box.raiseCameraAlert('workshop', 'camera-needs-login');
  await table();

  const region = filters();
  for (const heading of [
    'Filters',
    'Status',
    'Warnings',
    'Model',
    'Recording mode',
    'Recording resolution',
    'Login',
  ]) {
    expect(within(region).getByRole('heading', { name: heading })).toBeInTheDocument();
  }
  expect(within(region).getByRole('checkbox', { name: 'Online (8)' })).toBeInTheDocument();
  expect(within(region).getByRole('checkbox', { name: 'Unreachable (1)' })).toBeInTheDocument();
  expect(within(region).getByRole('checkbox', { name: 'Dome 2K (2)' })).toBeInTheDocument();
  expect(within(region).getByRole('checkbox', { name: 'Never (2)' })).toBeInTheDocument();
  expect(within(region).getByRole('checkbox', { name: '8MP (10)' })).toBeInTheDocument();
});

test('a filter narrows the table and is written to the address, without a history entry', async () => {
  const user = userEvent.setup();
  renderDevices();
  await table();
  const entries = window.history.length;

  await user.click(within(filters()).getByRole('checkbox', { name: 'Unreachable (1)' }));

  expect(await rowNames()).toEqual(['Workshop']);
  expect(window.location.hash).toBe('#/devices?status=unreachable');
  expect(window.history.length).toBe(entries);

  await user.click(within(filters()).getByRole('checkbox', { name: /^Connecting/ }));
  expect(await rowNames()).toEqual(['Cellar', 'Workshop']);
  expect(window.location.hash).toBe('#/devices?status=unreachable&status=connecting');
});

test('each section is one CheckboxTree, its counts a number at the right; a tick per section narrows the list', async () => {
  const user = userEvent.setup();
  renderDevices();
  await table();

  // The shared tree, one per section, with no "all" row: a section has no parent here.
  const status = within(filters()).getByRole('group', { name: 'Status' });
  const online = within(status).getByRole('checkbox', { name: 'Online (8)' });
  expect(online.closest('li')).toHaveTextContent(/^Online8$/);
  expect(within(status).queryByRole('checkbox', { name: /^All/ })).toBeNull();

  const model = within(filters()).getByRole('group', { name: 'Model' });
  await user.click(within(model).getByRole('checkbox', { name: 'Bullet 4K (3)' }));
  expect(await rowNames()).toHaveLength(3);
  await user.click(online);
  // Sections narrow together: Bullet 4K and online; each count says what its tick would show.
  const both = await rowNames();
  expect(both.length).toBeLessThanOrEqual(3);
  const onlineNow = within(status).getByRole('checkbox', { name: /^Online \(\d+\)$/ });
  expect(onlineNow.getAttribute('aria-label')).toBe(`Online (${String(both.length)})`);
  expect(window.location.hash).toContain('status=online');
  expect(window.location.hash).toContain('model=');
  await user.click(within(model).getByRole('checkbox', { name: /^Bullet 4K/ }));
  expect(window.location.hash).not.toContain('model=');
});

test('filters, the search, the view and the sort survive a reload from the address', async () => {
  window.history.replaceState(null, '', '#/devices?q=bullet&mode=always&sort=name&dir=desc');
  renderDevices();

  expect(await rowNames()).toEqual(['Orchard', 'Gate', 'Gantry', 'Dune']);
  expect(within(filters()).getByRole('searchbox', { name: 'Search devices' })).toHaveValue(
    'bullet',
  );
  expect(within(filters()).getByRole('checkbox', { name: /^Always/ })).toBeChecked();
  expect(screen.getByRole('columnheader', { name: 'Name' })).toHaveAttribute(
    'aria-sort',
    'descending',
  );
});

test('the search and sorting are written to the address as they change', async () => {
  const user = userEvent.setup();
  renderDevices();
  await table();

  await user.type(within(filters()).getByRole('searchbox', { name: 'Search devices' }), 'dome');
  expect(window.location.hash).toBe('#/devices?q=dome');
  // Without a chosen column the list is by name, and the Name header says so.
  expect(await rowNames()).toEqual(['Stairs', 'Workshop', 'Yard']);
  const header = screen.getByRole('columnheader', { name: 'Name' });
  expect(header).toHaveAttribute('aria-sort', 'ascending');

  await user.click(within(header).getByRole('button'));
  expect(window.location.hash).toBe('#/devices?q=dome&sort=name&dir=desc');
  expect(await rowNames()).toEqual(['Yard', 'Workshop', 'Stairs']);

  await user.click(within(header).getByRole('button'));
  expect(window.location.hash).toBe('#/devices?q=dome');
  expect(await rowNames()).toEqual(['Stairs', 'Workshop', 'Yard']);
});

test('nothing matching says so and offers to clear the filters', async () => {
  const user = userEvent.setup();
  renderDevices();
  await table();

  await user.type(within(filters()).getByRole('searchbox', { name: 'Search devices' }), 'nothing');
  expect(screen.getByText(/No cameras match the filters/)).toBeInTheDocument();

  await user.click(within(await table()).getByRole('button', { name: 'Clear filters' }));
  expect(await rowNames()).toHaveLength(10);
  expect(window.location.hash).toBe('#/devices');
});

test('"Needs its login" keeps the cameras health names, and the row is marked', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-needs-login');
  renderDevices({ box });
  await table();

  const option = await within(filters()).findByRole('checkbox', { name: 'Needs its login (1)' });
  await user.click(option);

  expect(await rowNames()).toEqual(['Workshop']);
  expect(screen.getByRole('row', { name: /Workshop/ })).toHaveTextContent('needs its login');
  expect(window.location.hash).toBe('#/devices?login=needs');
});

test('a camera health names gets an alert badge after its name, and its dot and status stay the connection', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-refused');
  box.raiseCameraAlert('workshop', 'camera-not-recorded');
  box.raiseCameraAlert('yard', 'stream-stopped', undefined, 'warning');
  renderDevices({ box });
  await table();

  const workshop = await screen.findByRole('row', { name: /Workshop/ });
  const badge = within(workshop).getByRole('button', { name: '2 warnings on Workshop' });
  expect(badge).toHaveTextContent('2 warnings');
  // One says "Warning" (a health item is a warning, 1d question 15); a camera health does not name has no badge.
  const yard = screen.getByRole('row', { name: /Yard/ });
  expect(within(yard).getByRole('button', { name: 'Warning on Yard' })).toHaveTextContent(
    'Warning',
  );
  expect(
    within(screen.getByRole('row', { name: /Stairs/ })).queryByRole('button', { name: /alert/i }),
  ).not.toBeInTheDocument();
  // The status is still the connection: an alert does not turn the camera's state into one.
  expect(workshop).toHaveTextContent(/online|connecting|unreachable/i);
  expect(workshop).not.toHaveTextContent('Needs attention');

  // The tip lists each alert in the top bar's words, and the badge is described by it.
  // The badge is a button, so the keyboard reaches it, and its focus opens the tip.
  act(() => {
    badge.focus();
  });
  const tip = await screen.findByRole('tooltip');
  expect(badge).toHaveAccessibleDescription('A camera was refused A camera is not recorded');
  expect(
    within(tip)
      .getAllByRole('listitem')
      .map((item) => item.textContent),
  ).toEqual(['A camera was refused', 'A camera is not recorded']);

  // Escape closes it.
  await user.keyboard('{Escape}');
  expect(tip).not.toBeVisible();
});

test('an info alert gives no badge and no count, and a warning does', async () => {
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('gate', 'camera-clock-rate-corrected', undefined, 'info');
  renderDevices({ box, refreshMs: 50 });
  await table();

  expect(
    await within(filters()).findByRole('checkbox', { name: 'With warnings (0)' }),
  ).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Warning on / })).not.toBeInTheDocument();

  // A warning on the same camera is shown, and only it.
  box.raiseCameraAlert('gate', 'stream-stopped', undefined, 'warning');
  expect(
    await screen.findByRole('button', { name: 'Warning on Gate' }, { timeout: 3000 }),
  ).toBeInTheDocument();
});

test('"With warnings" is a group of its own, keeps the cameras health names, and lives in the address', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-refused');
  box.raiseCameraAlert('yard', 'stream-stopped', undefined, 'warning');
  renderDevices({ box });
  await table();

  const group = await within(filters()).findByRole('checkbox', { name: 'With warnings (2)' });
  // Not among the connection states.
  expect(
    within(filters()).getByRole('heading', { name: 'Status' }).parentElement,
  ).not.toContainElement(group);
  await user.click(group);

  expect((await rowNames()).sort()).toEqual(['Workshop', 'Yard']);
  expect(window.location.hash).toBe('#/devices?alerts=with');

  // A status filter narrows it further; the alert group is another source, not a status.
  await user.click(within(filters()).getByRole('checkbox', { name: /^Unreachable/ }));
  expect(window.location.hash).toBe('#/devices?status=unreachable&alerts=with');
  // Workshop is the demo's unreachable camera: the two groups together keep exactly it.
  expect(await rowNames()).toEqual(['Workshop']);
});

test('an address with the alerts filter opens the filtered list, and the grid and the phone cards carry the badge', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-needs-login');
  window.history.replaceState(null, '', '#/devices?alerts=with');
  renderDevices({ box });

  expect(await rowNames()).toEqual(['Workshop']);
  expect(
    await within(filters()).findByRole('checkbox', { name: 'With warnings (1)', checked: true }),
  ).toBeInTheDocument();

  await user.click(within(filters()).getByRole('radio', { name: 'Grid' }));
  const grid = screen.getByRole('list', { name: 'Cameras' });
  expect(within(grid).getAllByRole('listitem')).toHaveLength(1);
  expect(within(grid).getByRole('button', { name: 'Warning on Workshop' })).toBeInTheDocument();
});

test('the grid shows the same cameras as live pictures with their names, with the same filters', async () => {
  const user = userEvent.setup();
  renderDevices();
  await table();

  await user.click(within(filters()).getByRole('checkbox', { name: /^Dome 2K/ }));
  await user.click(within(filters()).getByRole('radio', { name: 'Grid' }));

  const grid = screen.getByRole('list', { name: 'Cameras' });
  expect(within(grid).getAllByRole('figure')).toHaveLength(2);
  expect(
    within(grid)
      .getAllByRole('link')
      .map((link) => link.textContent),
  ).toEqual(['Workshop', 'Yard']);
  expect(screen.queryByRole('table')).not.toBeInTheDocument();
  expect(window.location.hash).toBe('#/devices?model=Dome+2K&view=grid');

  // A camera's name opens its panel.
  await user.click(within(grid).getByRole('link', { name: 'Yard' }));
  expect(await screen.findByRole('complementary', { name: 'Yard' })).toBeInTheDocument();
});

afterEach(() => {
  vi.unstubAllGlobals();
});

/** A window of this width, as far as the media queries the screen asks go. */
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

test('the Resolution header is short on screen and says its full name', async () => {
  renderDevices();
  const header = (await table()).querySelector('th[aria-label="Recording resolution"]');
  expect(header).toHaveTextContent('Resolution');
  expect(screen.getByRole('columnheader', { name: 'Recording resolution' })).toBe(header);
  expect(
    within(screen.getByRole('row', { name: /Gate/ })).getAllByRole('cell')[6],
  ).toHaveTextContent('–');
});

test('at 1440 px the panel docks: the filters fold for it and come back when it closes', async () => {
  viewportWidth(1440);
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));

  expect(await screen.findByRole('complementary', { name: 'Gate' })).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Show filters' })).toHaveAttribute(
    'aria-expanded',
    'false',
  );

  // Another camera keeps it folded; closing unfolds it.
  await user.click(within(await table()).getByRole('button', { name: 'Yard' }));
  expect(screen.getByRole('button', { name: 'Show filters' })).toBeInTheDocument();
  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });
  expect(screen.getByRole('button', { name: 'Hide filters' })).toHaveAttribute(
    'aria-expanded',
    'true',
  );
});

test('a fold the person chose while the panel was open is kept when it closes', async () => {
  viewportWidth(1440);
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  await screen.findByRole('complementary', { name: 'Gate' });

  await user.click(screen.getByRole('button', { name: 'Show filters' }));
  await user.click(screen.getByRole('button', { name: 'Hide filters' }));
  await user.click(
    within(screen.getByRole('complementary', { name: 'Gate' })).getByRole('button', {
      name: 'Close',
    }),
  );

  await waitFor(() => {
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });
  expect(screen.getByRole('button', { name: 'Show filters' })).toBeInTheDocument();
});

test('at 1600 px the filters stay open beside the docked panel; where the docked table would not fit beside it it is modal', async () => {
  viewportWidth(1600);
  const user = userEvent.setup();
  const { unmount } = renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  expect(await screen.findByRole('complementary', { name: 'Gate' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Hide filters' })).toBeInTheDocument();
  unmount();

  // 1366: rail, folded filters and padding 130 + the 560 px panel leave the table 676 px, under its 700.
  viewportWidth(1366);
  window.history.replaceState(null, '', '#/devices');
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  expect(await screen.findByRole('dialog', { name: 'Gate' })).toBeInTheDocument();
});

test('a deep link to an unknown camera does not fold the filters', async () => {
  viewportWidth(1280);
  window.history.replaceState(null, '', '#/devices/nowhere');
  renderDevices();
  await table();

  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Hide filters' })).toHaveAttribute(
      'aria-expanded',
      'true',
    );
  });
  expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
});

test('a deep link to a camera folds the filters for its docked panel', async () => {
  viewportWidth(1440);
  window.history.replaceState(null, '', '#/devices/gate');
  renderDevices();

  expect(await screen.findByRole('complementary', { name: 'Gate' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Show filters' })).toHaveAttribute(
    'aria-expanded',
    'false',
  );
});

/** A window that can be resized: its media queries tell their listeners when they flip. */
function resizableViewport(initial: number) {
  let width = initial;
  const listeners = new Set<() => void>();
  vi.stubGlobal('matchMedia', (query: string) => {
    const max = /max-width:\s*(\d+)px/.exec(query);
    return {
      get matches() {
        return max ? width <= Number(max[1]) : false;
      },
      media: query,
      addEventListener: (_: string, listener: () => void) => listeners.add(listener),
      removeEventListener: (_: string, listener: () => void) => listeners.delete(listener),
    };
  });
  return (next: number) => {
    width = next;
    act(() => {
      for (const listener of [...listeners]) listener();
    });
  };
}

test('narrowing the window with the panel open folds the filters', async () => {
  const resize = resizableViewport(1600);
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  await screen.findByRole('complementary', { name: 'Gate' });
  expect(screen.getByRole('button', { name: 'Hide filters' })).toBeInTheDocument();

  resize(1440);
  expect(screen.getByRole('complementary', { name: 'Gate' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Show filters' })).toHaveAttribute(
    'aria-expanded',
    'false',
  );

  // Wide again, the room is back, and so are the filters.
  resize(1600);
  expect(screen.getByRole('button', { name: 'Hide filters' })).toBeInTheDocument();
});

test('in the grid, the camera the panel shows lets go of its stream until the panel lets go', async () => {
  const user = userEvent.setup();
  renderDevices();
  await table();
  await user.click(within(filters()).getByRole('radio', { name: 'Grid' }));
  const grid = screen.getByRole('list', { name: 'Cameras' });
  const card = (name: string) =>
    within(grid)
      .getAllByRole('figure')
      .find((figure) => within(figure).queryByRole('link', { name }));

  await user.click(within(grid).getByRole('link', { name: 'Yard' }));
  const panel = await screen.findByRole('complementary', { name: 'Yard' });

  expect(card('Yard')).toHaveAttribute('data-state', 'held');
  expect(card('Yard')).toHaveTextContent('Shown in the panel');
  expect(within(panel).getByRole('figure', { name: 'Yard' })).not.toHaveAttribute(
    'data-state',
    'held',
  );
  // Only one figure of Yard is not held: the panel's.
  expect(
    screen
      .getAllByRole('figure', { name: 'Yard' })
      .filter((figure) => figure.getAttribute('data-state') !== 'held'),
  ).toHaveLength(1);

  // Another camera takes the panel: Yard's card plays again, Gate's lets go.
  await user.click(within(grid).getByRole('link', { name: 'Gate' }));
  await screen.findByRole('complementary', { name: 'Gate' });
  expect(card('Yard')).not.toHaveAttribute('data-state', 'held');
  expect(card('Gate')).toHaveAttribute('data-state', 'held');
});

// ---------- The panel ----------

test('a row opens the docked panel on Overview, with the title focused and the address set', async () => {
  const user = userEvent.setup();
  renderDevices();

  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));

  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  expect(within(panel).getByRole('heading', { name: 'Gate' })).toHaveFocus();
  expect(within(panel).getByRole('tab', { name: 'Overview' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  expect(within(panel).getByRole('tab', { name: 'Settings' })).toBeInTheDocument();
  expect(window.location.hash).toBe('#/devices/gate');
  // The page stays usable beside it.
  expect(screen.getByRole('table', { name: 'Devices' })).not.toHaveAttribute('inert');
  expect(within(await table()).getByRole('button', { name: 'Gate' })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
});

test('a camera that reports PTZ with its PTZ controls switched off says so in its facts, and one switched on says nothing', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('yard', {
    values: { 'ptz.enabled': false },
  });
  renderDevices({ box });
  await user.click(within(await table()).getByRole('button', { name: 'Yard' }));
  const yard = await screen.findByRole('complementary', { name: 'Yard' });
  await waitFor(() => {
    expect(yard.querySelector('dl')).toHaveTextContent('Reports PTZ (switched off)');
  });

  await user.click(within(await table()).getByRole('button', { name: 'Gantry' }));
  const gantry = await screen.findByRole('complementary', { name: 'Gantry' });
  await act(async () => {
    await Promise.resolve();
  });
  expect(gantry.querySelector('dl')).not.toHaveTextContent('Reports PTZ');
});

test('the overview shows the picture, readings, the recordings link and the facts, never a login', async () => {
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });

  expect(within(panel).getByRole('figure', { name: 'Gate' })).toBeInTheDocument();
  expect(within(panel).getByRole('list', { name: 'Readings' })).toHaveTextContent(
    /Online.*Records always.*No events yet/,
  );
  expect(within(panel).getByRole('link', { name: 'View recordings' })).toHaveAttribute(
    'href',
    '#/timeline/gate',
  );
  const facts = panel.querySelector('dl');
  expect(facts).toHaveTextContent('Bullet 4K');
  expect(facts).toHaveTextContent('192.0.2.21');
  expect(facts).toHaveTextContent('3840×2160, H.265, 20 fps');
  expect(facts).toHaveTextContent('640×360, H.264, 15 fps');
  expect(facts).toHaveTextContent('Runs what was asked');
  // No login in any form; "ONVIF backchannel" (how the camera is talked through) is a capability, not a login.
  expect(panel).not.toHaveTextContent(
    /password|user ?name|credential|onvif[ :-]*(user|login|account)/i,
  );
  // The cameras' own login, by value: the password anywhere, the user name as a word of its own.
  expect(panel).not.toHaveTextContent(MOCK_ONVIF_PASSWORD);
  expect(panel.textContent).not.toMatch(
    new RegExp(`\\b${MOCK_ONVIF_USERNAME}\\b(?! backchannel)`, 'i'),
  );
});

test('a camera health speaks about says why, in words', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-needs-login');
  box.raiseCameraAlert(
    'cellar',
    'camera-refused',
    'The recorder refused this camera: no codec it knows.',
  );
  renderDevices({ box });

  await user.click(within(await table()).getByRole('button', { name: 'Workshop' }));
  const workshop = await screen.findByRole('complementary', { name: 'Workshop' });
  await waitFor(() => {
    expect(workshop).toHaveTextContent('The login of this camera cannot be opened');
  });
  expect(workshop).toHaveTextContent('Needs to be entered again');
  // It does not also claim to run what was asked: it waits for its login.
  expect(workshop).toHaveTextContent('Waiting for its login');
  expect(workshop).not.toHaveTextContent('Runs what was asked');

  await user.click(within(await table()).getByRole('button', { name: 'Cellar' }));
  const cellar = await screen.findByRole('complementary', { name: 'Cellar' });
  expect(cellar).toHaveTextContent('Not as asked');
  expect(cellar).toHaveTextContent('no codec it knows');
});

test('the Status row says the word alone, and its reason on a second line without a colon', async () => {
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Cellar' }));
  const cellar = await screen.findByRole('complementary', { name: 'Cellar' });

  const label = within(cellar).getByText('Status', { selector: 'dt' });
  const [word, reason] = Array.from(label.parentElement?.querySelectorAll('dd') ?? []);
  expect(word).toHaveTextContent(/^Connecting$/);
  expect(reason).toHaveTextContent(
    /^This camera was sending video and stopped\. Bullseye keeps trying to reconnect\.$/,
  );
  expect(label.parentElement?.textContent).not.toContain(':');
});

test('another row swaps the panel, and Escape closes it and returns the focus to the row', async () => {
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  await screen.findByRole('complementary', { name: 'Gate' });

  await user.click(within(await table()).getByRole('button', { name: 'Yard' }));
  expect(await screen.findByRole('complementary', { name: 'Yard' })).toBeInTheDocument();
  expect(screen.queryByRole('complementary', { name: 'Gate' })).not.toBeInTheDocument();
  expect(window.location.hash).toBe('#/devices/yard');

  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });
  expect(within(await table()).getByRole('button', { name: 'Yard' })).toHaveFocus();
  expect(window.location.hash).toBe('#/devices');
});

test('the open camera keeps the filters in its address, and closing keeps them', async () => {
  const user = userEvent.setup();
  renderDevices();
  await table();
  await user.click(within(filters()).getByRole('checkbox', { name: /^Dome 2K/ }));

  await user.click(within(await table()).getByRole('button', { name: 'Yard' }));
  expect(window.location.hash).toBe('#/devices/yard?model=Dome+2K');
  await user.click(
    within(await screen.findByRole('complementary', { name: 'Yard' })).getByRole('button', {
      name: 'Close',
    }),
  );
  await waitFor(() => {
    expect(window.location.hash).toBe('#/devices?model=Dome+2K');
  });
  expect(await rowNames()).toEqual(['Workshop', 'Yard']);
});

/** A number a camera overrides from its Settings tab: its talk volume. */
async function editTalkVolume(user: ReturnType<typeof userEvent.setup>, panel: HTMLElement) {
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const days = await within(panel).findByRole('spinbutton', { name: 'Talk volume' });
  await user.clear(days);
  await user.type(days, '12');
  return days;
}

test('the Settings tab is the camera settings of Settings, and unsaved edits guard a swap', async () => {
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await editTalkVolume(user, panel);
  expect(within(panel).getByText('1 unsaved change')).toBeInTheDocument();

  await user.click(within(await table()).getByRole('button', { name: 'Yard' }));
  const ask = await screen.findByRole('dialog', { name: 'Discard changes to Gate?' });
  expect(within(ask).getByRole('button', { name: 'Cancel' })).toHaveFocus();
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  expect(screen.getByRole('complementary', { name: 'Gate' })).toBeInTheDocument();
  expect(within(panel).getByRole('spinbutton', { name: 'Talk volume' })).toHaveValue(12);
  expect(window.location.hash).toBe('#/devices/gate');

  await user.click(within(await table()).getByRole('button', { name: 'Yard' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Discard changes to Gate?' })).getByRole(
      'button',
      {
        name: 'Discard changes',
      },
    ),
  );
  expect(await screen.findByRole('complementary', { name: 'Yard' })).toBeInTheDocument();
});

test('a camera setting saved from Devices is the camera override Settings shows', async () => {
  const user = userEvent.setup();
  const { box } = renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await editTalkVolume(user, panel);

  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(await within(panel).findByText(/Saved for this camera at/)).toBeInTheDocument();
  // Save's own state says it: no toast that only says it was saved.
  expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(screen.queryByText('Settings saved')).toBeNull();
  const client = createApiClient({ fetch: box.fetch });
  const gate = await client.getCameraSettings('gate');
  expect(gate.values.find((value) => value.path === 'audio.talk_volume')).toMatchObject({
    value: 12,
    source: 'camera',
  });
});

// ---------- Actions ----------

test('Rename asks for the name, refuses a blank one at the field, and renames everywhere', async () => {
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });

  await user.click(within(panel).getByRole('button', { name: 'Rename' }));
  const dialog = screen.getByRole('dialog', { name: 'Rename camera' });
  const field = within(dialog).getByRole('textbox', { name: 'Name' });
  expect(field).toHaveValue('Gate');
  await user.clear(field);
  expect(within(dialog).getByRole('button', { name: 'Save' })).toBeDisabled();

  await user.type(field, 'Front gate');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));

  expect(await screen.findByRole('complementary', { name: 'Front gate' })).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(within(await table()).getByRole('button', { name: 'Front gate' })).toBeInTheDocument();
  expect(
    screen
      .getAllByRole('status')
      .some((region) => region.textContent === 'Gate is now called Front gate.'),
  ).toBe(true);

  // Closing after the rename returns the focus to the row under its new name.
  await user.click(
    within(screen.getByRole('complementary', { name: 'Front gate' })).getByRole('heading', {
      name: 'Front gate',
    }),
  );
  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });
  expect(within(await table()).getByRole('button', { name: 'Front gate' })).toHaveFocus();
});

test('Rename shows the server refusal at the field and keeps the dialog', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  renderDevices({ box }, (input, init) =>
    init?.method === 'PATCH'
      ? Promise.resolve(
          Response.json(
            {
              type: 'urn:bullseye:problem:validation',
              title: 'The camera cannot be renamed like this',
              status: 422,
              errors: [{ path: 'name', message: 'That name is taken by the recorder.' }],
            },
            { status: 422, headers: { 'Content-Type': 'application/problem+json' } },
          ),
        )
      : box.fetch(input, init),
  );
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('button', { name: 'Rename' }));
  const dialog = screen.getByRole('dialog', { name: 'Rename camera' });
  const field = within(dialog).getByRole('textbox', { name: 'Name' });

  await user.type(field, ' 2');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(field).toHaveFocus();
  });
  expect(field).toHaveAttribute('aria-invalid', 'true');
  expect(dialog).toHaveTextContent('That name is taken by the recorder.');
  expect(screen.getByRole('complementary', { name: 'Gate' })).toBeInTheDocument();
});

test('Replace login takes the addresses and login again; the password is sent once, and the alert goes', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-needs-login');
  const sent: unknown[] = [];
  renderDevices({ box }, (input, init) => {
    if (init?.method === 'PUT')
      sent.push(JSON.parse(typeof init.body === 'string' ? init.body : 'null'));
    return box.fetch(input, init);
  });
  await user.click(within(await table()).getByRole('button', { name: 'Workshop' }));
  const panel = await screen.findByRole('complementary', { name: 'Workshop' });
  await within(panel).findByText(/cannot be opened/);

  await user.click(
    within(panel).getAllByRole('button', { name: 'Replace login' })[0] as HTMLElement,
  );
  const dialog = screen.getByRole('dialog', { name: 'Replace the login of Workshop' });
  await user.type(within(dialog).getByLabelText('Main stream address'), 'http://192.0.2.10/main');
  await user.type(within(dialog).getByLabelText('Camera username (optional)'), 'viewer');
  await user.type(within(dialog).getByLabelText('Camera password (optional)'), 'made-up-2');
  await user.click(within(dialog).getByRole('button', { name: 'Save login' }));

  // Refused at the field: the field is marked and focused, and the password stays for the next send.
  const main = within(dialog).getByLabelText('Main stream address');
  await waitFor(() => {
    expect(main).toHaveFocus();
  });
  expect(main).toHaveAttribute('aria-invalid', 'true');
  expect(within(dialog).getByLabelText('Camera password (optional)')).toHaveValue('made-up-2');

  await user.clear(main);
  await user.type(main, 'rtsp://192.0.2.10/main');
  await user.click(within(dialog).getByRole('button', { name: 'Save login' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(sent.at(-1)).toEqual({
    mainAddress: 'rtsp://192.0.2.10/main',
    subAddress: null,
    username: 'viewer',
    password: 'made-up-2',
  });
  await waitFor(() => {
    expect(panel).not.toHaveTextContent('Needs to be entered again');
  });
});

test('Replace login takes a login typed into the link out of it, into the login fields', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const sent: unknown[] = [];
  renderDevices({ box }, (input, init) => {
    if (init?.method === 'PUT')
      sent.push(JSON.parse(typeof init.body === 'string' ? init.body : 'null'));
    return box.fetch(input, init);
  });
  await user.click(within(await table()).getByRole('button', { name: 'Workshop' }));
  const panel = await screen.findByRole('complementary', { name: 'Workshop' });
  await user.click(
    within(panel).getAllByRole('button', { name: 'Replace login' })[0] as HTMLElement,
  );
  const dialog = screen.getByRole('dialog', { name: 'Replace the login of Workshop' });

  await user.type(
    within(dialog).getByLabelText('Main stream address'),
    'rtsp://viewer:p@ss:w0rd@192.0.2.10/main',
  );
  await user.tab();

  expect(within(dialog).getByLabelText('Main stream address')).toHaveValue(
    'rtsp://192.0.2.10/main',
  );
  expect(within(dialog).getByLabelText('Camera username (optional)')).toHaveValue('viewer');
  expect(within(dialog).getByLabelText('Camera password (optional)')).toHaveValue('p@ss:w0rd');
  // The note is a live region, filled after it renders.
  await waitFor(() => {
    expect(dialog).toHaveTextContent(
      'The login was taken out of the link and put in the login fields.',
    );
  });
  await user.click(within(dialog).getByRole('button', { name: 'Save login' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(sent.at(-1)).toEqual({
    mainAddress: 'rtsp://192.0.2.10/main',
    subAddress: null,
    username: 'viewer',
    password: 'p@ss:w0rd',
  });
});

test('Remove camera confirms, says the footage is kept, and returns the focus to the list', async () => {
  const user = userEvent.setup();
  renderDevices();
  await user.click(within(await table()).getByRole('button', { name: 'Yard' }));
  const panel = await screen.findByRole('complementary', { name: 'Yard' });

  await user.click(within(panel).getByRole('button', { name: 'Remove camera' }));
  const ask = screen.getByRole('dialog', { name: 'Remove Yard?' });
  expect(ask).toHaveTextContent('Its footage is kept');
  // An admin starts on the safe choice, keeping the footage: Enter there removes nothing.
  expect(
    within(ask).getByRole('radio', { name: 'Keep footage until space needs it' }),
  ).toHaveFocus();
  await user.click(within(ask).getByRole('button', { name: 'Remove camera' }));

  await waitFor(() => {
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });
  expect(await rowNames()).not.toContain('Yard');
  expect(window.location.hash).toBe('#/devices');
  await waitFor(() => {
    expect(document.activeElement).not.toBe(document.body);
  });
  expect(document.activeElement?.closest('table, h2')).not.toBeNull();
  expect(
    screen
      .getAllByRole('status')
      .some((region) => region.textContent.startsWith('Yard was removed.')),
  ).toBe(true);
});

/** The mock's fetch, with the address of every DELETE of a device kept. */
function deletesOf(box: MockControlPlane): { fetch: Fetch; deletes: string[] } {
  const deletes: string[] = [];
  const fetch: Fetch = (input, init) => {
    const url = input;
    if (init?.method === 'DELETE' && url.includes('/devices/')) deletes.push(url);
    return box.fetch(input, init);
  };
  return { fetch, deletes };
}

async function askToRemoveYard(user: ReturnType<typeof userEvent.setup>) {
  await user.click(within(await table()).getByRole('button', { name: 'Yard' }));
  const panel = await screen.findByRole('complementary', { name: 'Yard' });
  await user.click(within(panel).getByRole('button', { name: 'Remove camera' }));
  return screen.getByRole('dialog', { name: 'Remove Yard?' });
}

test('an admin is asked what becomes of the footage, keeping it by default as before', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const { fetch, deletes } = deletesOf(box);
  renderDevices({ box }, fetch);

  const ask = await askToRemoveYard(user);
  const choices = within(ask).getByRole('radiogroup', { name: 'Its footage' });
  expect(
    within(choices).getByRole('radio', { name: 'Keep footage until space needs it' }),
  ).toBeChecked();
  expect(within(choices).getByRole('radio', { name: 'Delete its footage too' })).not.toBeChecked();
  expect(ask).toHaveTextContent('Its footage is kept');
  await user.click(within(ask).getByRole('button', { name: 'Remove camera' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(deletes).toHaveLength(1);
  expect(deletes[0]).toMatch(/\/devices\/yard$/);
});

test('choosing to delete its footage too says it cannot be undone and asks Bullseye to delete it', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const { fetch, deletes } = deletesOf(box);
  renderDevices({ box }, fetch);

  const ask = await askToRemoveYard(user);
  await user.click(within(ask).getByRole('radio', { name: 'Delete its footage too' }));
  expect(ask).toHaveTextContent('This cannot be undone');
  expect(ask).toHaveTextContent('open cases hold');
  await user.click(within(ask).getByRole('button', { name: 'Remove camera' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(deletes).toHaveLength(1);
  expect(deletes[0]).toMatch(/\/devices\/yard\?footage=delete$/);
});

test('when the camera goes and its footage does not, the dialog stays and says so on its button, and deleting again from it finishes', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const asked: string[] = [];
  const fetch: Fetch = async (input, init) => {
    asked.push(`${init?.method ?? 'GET'} ${input}`);
    if (init?.method === 'DELETE' && input.endsWith('/devices/yard?footage=delete')) {
      // The camera is removed; its footage is not deleted yet.
      await box.fetch(input.replace('?footage=delete', ''), init);
      return new Response(
        JSON.stringify({
          type: 'urn:bullseye:problem:footage-not-deleted',
          title: 'The camera was removed and its footage was not deleted yet',
          status: 503,
        }),
        { status: 503, headers: { 'Content-Type': 'application/problem+json' } },
      );
    }
    if (init?.method === 'DELETE' && input.endsWith('/deleted-cameras/yard/footage')) {
      return new Response(
        JSON.stringify({
          cameraId: 'yard',
          name: 'Yard',
          deletedBytes: 1,
          deletedSegments: 1,
          keptBytes: 0,
          keptSegments: 0,
          cases: 0,
          leftBytes: 0,
        }),
        { status: 200, headers: { 'Content-Type': 'application/json' } },
      );
    }
    return box.fetch(input, init);
  };
  renderDevices({ box }, fetch);

  const ask = await askToRemoveYard(user);
  await user.click(within(ask).getByRole('radio', { name: 'Delete its footage too' }));
  await user.click(within(ask).getByRole('button', { name: 'Remove camera' }));

  // The dialog stays, the failure on its confirm button, which now deletes the footage left behind.
  const again = await within(ask).findByRole('button', { name: 'Delete footage' });
  expect(again).toHaveAttribute('data-save-failed');
  expect(again.getAttribute('aria-description')).toMatch(/footage was not deleted/);
  expect(ask).toHaveTextContent('Storage per camera');
  expect(screen.getByRole('dialog', { name: 'Remove Yard?' })).toBeInTheDocument();

  await user.click(again);

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(asked).toContain('DELETE api/v1/deleted-cameras/yard/footage');
  expect(await rowNames()).not.toContain('Yard');
});

test('someone who may remove a camera but is not an admin is not offered to delete its footage', async () => {
  const user = userEvent.setup();
  render(
    <AsAdmin me={{ ...ADMIN_ME, isAdmin: false, level: 'custom' }}>
      <ApiContext
        value={createApiClient({
          fetch: createMockControlPlane(Date.now(), { retentionStrategy: 'days' }).fetch,
        })}
      >
        <Routed />
      </ApiContext>
    </AsAdmin>,
  );

  const ask = await askToRemoveYard(user);

  expect(within(ask).queryByRole('radiogroup')).toBeNull();
  expect(ask).toHaveTextContent('Its footage is kept');
});

// ---------- Live updates ----------

test('a refresh keeps unchanged rows as they are, and says when the open camera changes state', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  renderDevices({ box, refreshMs: 40 });
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  await screen.findByRole('complementary', { name: 'Gate' });
  const hallRow = screen.getByRole('row', { name: /Hall/ });
  const hallButton = within(hallRow).getByRole('button', { name: 'Hall' });

  act(() => {
    box.setDeviceStatus('gate', 'unreachable');
  });

  await waitFor(() => {
    expect(
      screen
        .getAllByRole('status')
        .some((region) => region.textContent === 'Gate is now unreachable.'),
    ).toBe(true);
  });
  expect(screen.getByRole('row', { name: /Hall/ })).toBe(hallRow);
  expect(within(hallRow).getByRole('button', { name: 'Hall' })).toBe(hallButton);
  expect(
    within(screen.getByRole('row', { name: /Gate/ })).getByText('Unreachable'),
  ).toBeInTheDocument();
});

test('a refresh keeps the edits of the open camera settings', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  renderDevices({ box, refreshMs: 40 });
  await user.click(within(await table()).getByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await editTalkVolume(user, panel);
  const client = createApiClient({ fetch: box.fetch });
  await client.renameDevice('yard', { name: 'Back yard' });

  expect(
    await within(await table()).findByRole('button', { name: 'Back yard' }),
  ).toBeInTheDocument();
  expect(within(panel).getByRole('spinbutton', { name: 'Talk volume' })).toHaveValue(12);
  expect(within(panel).getByText('1 unsaved change')).toBeInTheDocument();
});

test('the list is read again when the window gets the focus', async () => {
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  renderDevices({ box, refreshMs: 60_000 });
  await table();
  const client = createApiClient({ fetch: box.fetch });
  await client.renameDevice('hall', { name: 'Hallway' });

  act(() => {
    window.dispatchEvent(new FocusEvent('focus'));
  });

  expect(await within(await table()).findByRole('button', { name: 'Hallway' })).toBeInTheDocument();
});

test('health that cannot be read again keeps the needs-login marks, and says nothing twice', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-needs-login');
  let healthDown = false;
  let healthAsked = 0;
  renderDevices({ box, refreshMs: 30 }, (input, init) => {
    if (input.endsWith('/health')) {
      healthAsked += 1;
      if (healthDown) return Promise.reject(new TypeError('Failed to fetch'));
    }
    return box.fetch(input, init);
  });
  await user.click(within(await table()).getByRole('button', { name: 'Workshop' }));
  const panel = await screen.findByRole('complementary', { name: 'Workshop' });
  await within(panel).findByText(/cannot be opened/);

  healthDown = true;
  const asked = healthAsked;
  await waitFor(() => {
    expect(healthAsked).toBeGreaterThan(asked + 1);
  });

  expect(panel).toHaveTextContent('cannot be opened');
  expect(screen.getByRole('row', { name: /Workshop/ })).toHaveTextContent('needs its login');

  healthDown = false;
  const back = healthAsked;
  await waitFor(() => {
    expect(healthAsked).toBeGreaterThan(back + 1);
  });
  expect(
    screen
      .getAllByRole('status')
      .some((region) => region.textContent.startsWith('Workshop needs its login')),
  ).toBe(false);
});

// ---------- Phone: one dense row per camera (variant A) ----------

/** The phone list's row of a camera: the list item around its name's button. */
function phoneRow(name: string): HTMLElement {
  const list = screen.getByRole('list', { name: 'Devices' });
  const row = within(list).getByRole('button', { name }).closest('li');
  if (!row) throw new Error(`no row for ${name}`);
  return row;
}

/** The value at the end of a phone row, and which column it is. */
function detailOf(row: HTMLElement) {
  const detail = row.querySelector<HTMLElement>('[data-detail]');
  if (!detail) throw new Error('no detail');
  return { column: detail.dataset.detail, text: detail.textContent };
}

test('on a phone each camera is one row whose detail is the sorted column, the model when sorted by name or status', async () => {
  viewportWidth(390);
  window.history.replaceState(null, '', '#/devices?sort=address');
  const first = renderDevices();
  await screen.findByRole('list', { name: 'Devices' });
  expect(screen.queryByRole('table')).not.toBeInTheDocument();
  expect(detailOf(phoneRow('Gate'))).toEqual({
    column: 'address',
    text: 'Address: 192.0.2.21',
  });
  first.unmount();

  window.history.replaceState(null, '', '#/devices?sort=resolution');
  const second = renderDevices();
  await screen.findByRole('list', { name: 'Devices' });
  expect(detailOf(phoneRow('Gate'))).toMatchObject({ column: 'resolution' });
  expect(detailOf(phoneRow('Gate')).text).toMatch(/^Recording resolution: (\d+(\.\d)?MP|–)$/);
  second.unmount();

  for (const sort of ['', '?sort=status']) {
    window.history.replaceState(null, '', `#/devices${sort}`);
    const view = renderDevices();
    await screen.findByRole('list', { name: 'Devices' });
    expect(detailOf(phoneRow('Gate'))).toEqual({ column: 'model', text: 'Model: Bullet 4K' });
    view.unmount();
  }
});

test('on a phone the sheet’s Show picks another detail without changing the sort, and a new sort follows again', async () => {
  viewportWidth(390);
  const user = userEvent.setup();
  renderDevices();
  await screen.findByRole('list', { name: 'Devices' });

  await user.click(screen.getByRole('button', { name: /Sort & filter/ }));
  const sheet = screen.getByRole('dialog', { name: 'Sort & filter' });
  await user.click(within(sheet).getByRole('combobox', { name: 'Show' }));
  await user.click(screen.getByRole('option', { name: 'Address' }));
  expect(window.location.hash).toBe('#/devices');
  expect(detailOf(phoneRow('Gate'))).toEqual({
    column: 'address',
    text: 'Address: 192.0.2.21',
  });

  // Sorting by another column shows that column again.
  await user.click(within(sheet).getByRole('combobox', { name: 'Sort by' }));
  await user.click(screen.getByRole('option', { name: 'Recording mode' }));
  expect(detailOf(phoneRow('Gate'))).toMatchObject({ column: 'recordingMode' });
});

test('on a phone a sort that comes back with the address (back or forward) clears the Show choice too', async () => {
  viewportWidth(390);
  const user = userEvent.setup();
  renderDevices();
  await screen.findByRole('list', { name: 'Devices' });

  await user.click(screen.getByRole('button', { name: /Sort & filter/ }));
  const sheet = screen.getByRole('dialog', { name: 'Sort & filter' });
  await user.click(within(sheet).getByRole('combobox', { name: 'Show' }));
  await user.click(screen.getByRole('option', { name: 'Address' }));
  await user.click(within(sheet).getByRole('button', { name: /^Show \d+ cameras$/ }));
  expect(detailOf(phoneRow('Gate'))).toMatchObject({ column: 'address' });

  act(() => {
    window.location.hash = '#/devices?sort=lastEvent';
  });
  await waitFor(() => {
    expect(detailOf(phoneRow('Gate'))).toMatchObject({ column: 'lastEvent' });
  });
});

test('on a phone the sheet has no Show in the grid, where rows end with nothing', async () => {
  viewportWidth(390);
  const user = userEvent.setup();
  window.history.replaceState(null, '', '#/devices?view=grid');
  renderDevices();
  await screen.findByRole('list', { name: 'Cameras' });

  await user.click(screen.getByRole('button', { name: /Sort & filter/ }));
  const sheet = screen.getByRole('dialog', { name: 'Sort & filter' });
  expect(within(sheet).getByRole('combobox', { name: 'Sort by' })).toBeInTheDocument();
  expect(within(sheet).queryByRole('combobox', { name: 'Show' })).not.toBeInTheDocument();
});

test('on a phone the warning badge sits by the dot, never over the status', async () => {
  viewportWidth(390);
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-needs-login');
  renderDevices({ box });
  await screen.findByRole('list', { name: 'Devices' });

  const badge = await screen.findByRole('button', { name: 'Warning on Workshop' });
  const row = phoneRow('Workshop');
  const name = within(row).getByRole('button', { name: 'Workshop' });
  const status = row.querySelector<HTMLElement>('[data-status]');
  expect(row.contains(badge)).toBe(true);
  expect(status).toHaveTextContent('Unreachable');
  // Not in the status's box nor the name's, and before both in the row's order.
  expect(status?.contains(badge)).toBe(false);
  expect(name.contains(badge)).toBe(false);
  expect(badge.compareDocumentPosition(name) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(
    badge.compareDocumentPosition(status as Node) & Node.DOCUMENT_POSITION_FOLLOWING,
  ).toBeTruthy();
  // The glyph alone: its words are in its name, not on the row.
  expect(badge).not.toHaveTextContent('Warning');
});

test('on a phone the warning glyph takes the dot’s place, so every row’s lead holds one mark and the names line up', async () => {
  viewportWidth(390);
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.raiseCameraAlert('workshop', 'camera-needs-login');
  renderDevices({ box });
  const badge = await screen.findByRole('button', { name: 'Warning on Workshop' });

  const leads = Array.from(
    screen.getByRole('list', { name: 'Devices' }).querySelectorAll<HTMLElement>('[data-lead]'),
  );
  expect(leads).toHaveLength(10);
  for (const lead of leads) expect(lead.children).toHaveLength(1);
  const workshop = phoneRow('Workshop').querySelector('[data-lead]');
  expect(workshop?.contains(badge)).toBe(true);
  expect(phoneRow('Gate').querySelector('[data-lead]')?.textContent).toBe('');
});

test('on a phone a tap on a row opens the camera’s panel', async () => {
  viewportWidth(390);
  const user = userEvent.setup();
  renderDevices();
  await screen.findByRole('list', { name: 'Devices' });

  await user.click(within(phoneRow('Yard')).getByRole('button', { name: 'Yard' }));
  expect(await screen.findByRole('dialog', { name: 'Yard' })).toBeInTheDocument();
  expect(phoneRow('Yard')).toHaveAttribute('data-selected');
});
