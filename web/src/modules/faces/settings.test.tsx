import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import type { FaceCalibration } from '../../api/types';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../../screens/Settings';
import { CATALOG } from '../../screens/settings/search/catalog';
import manifest from './manifest.json';

/*
 * Face recognition's settings are the faces module's. The core draws none of them: its switch is on Settings
 * › Modules, a camera's own value and the module's own settings are its contributions. While the
 * catalogue has no face models it is not available yet, so nothing of it is drawn anywhere else.
 */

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

/**
 * The Settings page on the mock box. `available` gives its catalogue the face models' tasks (the
 * real one has none yet), and switches faces on for Yard.
 */
async function renderPage({
  available = true,
  calibration,
}: { available?: boolean; calibration?: FaceCalibration } = {}) {
  const box = createMockControlPlane(Date.now(), available ? { catalogued: manifest.models } : {});
  if (available) {
    await createApiClient({ fetch: box.fetch }).updateCameraSettings('yard', {
      values: { 'analysis.face_recognition': true },
    });
  }
  const writes: string[] = [];
  const fetch: Fetch = (input, init) => {
    const method = init?.method ?? 'GET';
    if (calibration && method === 'GET' && input === 'api/v1/faces/calibration') {
      return Promise.resolve(
        new Response(JSON.stringify(calibration), {
          status: 200,
          headers: { 'content-type': 'application/json' },
        }),
      );
    }
    if (method !== 'GET') {
      writes.push(
        `${method} ${input.replace(/^api\/v1\//, '')} ${typeof init?.body === 'string' ? init.body : ''}`,
      );
    }
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return { writes };
}

/** A camera panel's Settings tab, and its Detection group. */
async function cameraDetection(user: ReturnType<typeof userEvent.setup>, name = 'Gate') {
  window.location.hash = `#/settings/cameras/${name.toLowerCase()}`;
  const panel = await screen
    .findByRole('dialog', { name })
    .catch(() => screen.findByRole('complementary', { name }));
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const group = await within(panel).findByRole('region', { name: 'Detection' });
  await within(group).findByRole('radiogroup', { name: 'Woken by' });
  return { panel, group };
}

beforeEach(() => {
  window.location.hash = '#/settings/intelligence';
});

test('while faces are not available, no face row is drawn anywhere and the search finds none', async () => {
  await renderPage({ available: false });
  const card = await screen.findByRole('region', { name: 'Detection' });
  await within(card).findByRole('radiogroup', { name: 'Woken by' });
  expect(screen.queryByRole('switch', { name: 'Face recognition' })).toBeNull();
  expect(screen.queryByRole('region', { name: 'Face recognition' })).toBeNull();
  expect(screen.queryByRole('spinbutton', { name: 'Match threshold' })).toBeNull();

  document.body.innerHTML = '';
  window.location.hash = '#/settings?q=face';
  await renderPage({ available: false });
  await waitFor(() => {
    expect(
      screen.queryByRole('list', { name: 'Settings found' }) ??
        screen.queryByText(/No settings match/),
    ).not.toBeNull();
  });
  // Only its switch on Settings › Modules is found, and it cannot be turned on.
  for (const face of screen.queryAllByRole('switch', { name: 'Face recognition' })) {
    expect(face).toBeDisabled();
  }
  expect(screen.queryByRole('spinbutton', { name: 'Minimum face height' })).toBeNull();
  expect(screen.queryByText('Faces of unknown people')).toBeNull();
});

test('the core search catalogue names no face setting: the module brings its own', () => {
  expect(CATALOG.filter((entry) => /face/.test(entry.key))).toEqual([]);
});

test('faces on: its own settings are on its tab, and the Detection card has no face switch', async () => {
  await renderPage();
  const detection = await screen.findByRole('region', { name: 'Detection' });
  expect(within(detection).queryByRole('switch', { name: 'Face recognition' })).toBeNull();
  window.location.hash = '#/settings/intelligence/faces';
  const panel = await screen.findByRole('tabpanel', { name: 'Face recognition' });
  const card = await within(panel).findByRole('region', { name: 'Settings' });
  expect(within(card).getByRole('spinbutton', { name: 'Match threshold' })).toHaveValue(28);
  expect(within(card).getByRole('spinbutton', { name: 'Minimum face height' })).toHaveValue(80);
  expect(screen.queryByText('Labs')).toBeNull();
});

test('the threshold says which calibration rule applies: a raise, or how many more a lowering needs', async () => {
  window.location.hash = '#/settings/intelligence/faces';
  await renderPage({
    calibration: {
      reviewed: 40,
      wrong: 5,
      proposed: 0.35,
      current: 0.28,
      calibrated: false,
      rule: 'raise',
      lowerNeeds: null,
    },
  });
  const panel = await screen.findByRole('tabpanel', { name: 'Face recognition' });
  const card = await within(panel).findByRole('region', { name: 'Settings' });
  expect(await within(card).findByText('Raise to 35% suggested')).toBeInTheDocument();
  expect(within(card).getByText('Not calibrated yet')).toBeInTheDocument();
  // Never a promise of "under 1 in 100" the bound does not hold.
  expect(within(card).queryByText(/1 in 100/)).toBeNull();
});

test('with no raise, the note says how many more confirmed matches a lowering needs', async () => {
  window.location.hash = '#/settings/intelligence/faces';
  await renderPage({
    calibration: {
      reviewed: 35,
      wrong: 5,
      proposed: null,
      current: 0.28,
      calibrated: true,
      rule: null,
      lowerNeeds: 272,
    },
  });
  const panel = await screen.findByRole('tabpanel', { name: 'Face recognition' });
  const card = await within(panel).findByRole('region', { name: 'Settings' });
  expect(
    await within(card).findByText('Lowering needs 272 more confirmed matches'),
  ).toBeInTheDocument();
  expect(within(card).queryByText('Not calibrated yet')).toBeNull();
});

test('the threshold says "Not calibrated yet" on the faces tab only, as its note', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/intelligence/faces';
  await renderPage();
  const panel = await screen.findByRole('tabpanel', { name: 'Face recognition' });
  const card = await within(panel).findByRole('region', { name: 'Settings' });
  const threshold = within(card).getByRole('spinbutton', { name: 'Match threshold' });
  await waitFor(() => {
    expect(threshold).toHaveAccessibleDescription(/Not calibrated yet/);
  });
  expect(within(card).getAllByText('Not calibrated yet')).toHaveLength(1);
  // A camera's own threshold row has no such note: calibration is the global value's.
  const { group } = await cameraDetection(user, 'Yard');
  await within(group).findByRole('spinbutton', { name: 'Match threshold' });
  expect(within(group).queryByText('Not calibrated yet')).toBeNull();
}, 60_000);

test('faces tab draws middle tier as a choice: Automatic, On, Off', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/intelligence/faces';
  const { writes } = await renderPage();
  const panel = await screen.findByRole('tabpanel', { name: 'Face recognition' });
  const card = await within(panel).findByRole('region', { name: 'Settings' });
  const tier = await within(card).findByRole('radiogroup', { name: 'Middle tier' });
  expect(within(tier).getAllByRole('radio')).toEqual(
    ['Automatic', 'On', 'Off'].map((name) => within(tier).getByRole('radio', { name })),
  );
  expect(within(tier).getByRole('radio', { name: 'Automatic' })).toBeChecked();
  await user.click(within(tier).getByRole('radio', { name: 'Off' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(
    () => {
      expect(writes.find((write) => write.startsWith('PATCH settings'))).toMatch(
        /"faces\.middle_tier":"off"/,
      );
    },
    { timeout: 5000 },
  );
}, 30_000);

test('face vectors row: kept for 14 days, 0 to 3650, and unknown faces stay undrawn', async () => {
  window.location.hash = '#/settings/intelligence/faces';
  await renderPage();
  const panel = await screen.findByRole('tabpanel', { name: 'Face recognition' });
  const card = await within(panel).findByRole('region', { name: 'Settings' });
  const days = await within(card).findByRole('spinbutton', {
    name: 'Keep face vectors of unknown people for',
  });
  expect(days).toHaveValue(14);
  expect(days).toHaveAttribute('min', '0');
  expect(days).toHaveAttribute('max', '3650');
  expect(within(card).getByText('days')).toBeInTheDocument();
  expect(within(card).queryByText(/unknown_face_days|Faces of unknown people/)).toBeNull();
});

test("both rows are in a camera's faces block", async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras/yard';
  await renderPage();
  const { group } = await cameraDetection(user, 'Yard');
  await within(group).findByRole('switch', { name: 'Face recognition' });
  expect(within(group).getByRole('radiogroup', { name: 'Middle tier' })).toBeInTheDocument();
  expect(
    within(group).getByRole('spinbutton', { name: 'Keep face vectors of unknown people for' }),
  ).toHaveValue(14);
  expect(within(group).queryByText(/Faces of unknown people/)).toBeNull();
}, 60_000);

test('General has no face rows, on or off', async () => {
  window.location.hash = '#/settings/general';
  await renderPage();
  const form = await screen.findByRole('form', { name: 'General' });
  expect(within(form).getByRole('combobox', { name: 'Jurisdiction preset' })).toBeInTheDocument();
  expect(within(form).queryByRole('radiogroup', { name: 'Faces of unknown people' })).toBeNull();
  expect(within(form).queryByRole('switch', { name: 'Face recognition' })).toBeNull();
});

test("a camera's face switch is the module's row in its Detection group, and writes the camera layer", async () => {
  const user = userEvent.setup();
  // Straight to the camera, not through Intelligence first: the page behind is large.
  window.location.hash = '#/settings/cameras/yard';
  const { writes } = await renderPage();
  // Faces run on Yard alone: its block is in Yard's panel, and none in Gate's.
  const { panel, group } = await cameraDetection(user, 'Yard');
  const face = await within(group).findByRole('switch', { name: 'Face recognition' });
  expect(within(panel).getAllByRole('switch', { name: 'Face recognition' })).toEqual([face]);
  await user.click(face);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    // Off on Yard is the value it inherits: Yard follows the global setting again.
    expect(writes.find((write) => write.startsWith('PATCH devices/yard/settings'))).toMatch(
      /"inherit":\[[^\]]*"analysis\.face_recognition"/,
    );
  });
  const gate = await cameraDetection(user, 'Gate');
  expect(within(gate.group).queryByRole('switch', { name: 'Face recognition' })).toBeNull();
}, 60_000);
