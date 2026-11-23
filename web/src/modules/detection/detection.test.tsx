import { render, screen, waitFor, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { DETECTION_MODULE } from '../../api/mockPhase1f';
import type { ModuleInfo } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../../screens/Settings';
import { PickGroup, SOURCES, sourcesOffered, NO_PICK } from '../../filters/FilterFields';
import userEvent from '@testing-library/user-event';
import { DETECTION, detectionShown, modulesDrawn } from './detection';

/*
 * Detection as a module (1f Task 4, Q8 literal): with detection off on every camera its screens are
 * not drawn, and its switch stays in its panel on the Modules settings page.
 */

const NOW = Date.parse('2026-11-09T12:00:00Z');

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

/** The settings area on the mock box, with detection on (the demo's) or off on every camera. */
async function renderAt(hash: string, detecting: boolean, plates = false) {
  const box = createMockControlPlane(NOW, { detection: detecting });
  const api = createApiClient({ fetch: box.fetch });
  if (plates) await api.updateSettings({ values: { 'analysis.plates': true } });
  window.location.hash = hash;
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
}

const module = (on: boolean, state: ModuleInfo['state'] = on ? 'on' : 'off'): ModuleInfo => ({
  ...DETECTION_MODULE,
  on,
  onCameras: [],
  state,
});

beforeEach(() => {
  window.location.hash = '';
});

test('detection is drawn until the box says it is off on every camera', () => {
  expect(detectionShown([])).toBe(true);
  expect(detectionShown([module(true)])).toBe(true);
  expect(detectionShown([module(false)])).toBe(false);
  // A failed manifest says nothing of the switch: the detector may still run.
  expect(detectionShown([module(false, 'failed')])).toBe(true);
  expect(modulesDrawn(new Set(), [module(true)]).has(DETECTION)).toBe(true);
  expect(modulesDrawn(new Set(), [module(false)]).has(DETECTION)).toBe(false);
});

test('our detector is offered as a source only while detection is on, or when it is picked', () => {
  expect(sourcesOffered(true, NO_PICK)).toEqual(SOURCES);
  expect(sourcesOffered(false, NO_PICK)).not.toContain('server_analytics');
  expect(sourcesOffered(false, { include: [], leaveOut: ['server_analytics'] })).toContain(
    'server_analytics',
  );
});

test('the zone editor is absent while detection is off everywhere', async () => {
  await renderAt('#/settings/cameras/gate', false);
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await within(panel).findByRole('tab', { name: 'Streams' });
  await waitFor(() => {
    expect(within(panel).queryByRole('tab', { name: 'Zones' })).toBeNull();
  });
});

test('the zone editor is there while detection is on for a camera', async () => {
  await renderAt('#/settings/cameras/gate', true);
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  expect(await within(panel).findByRole('tab', { name: 'Zones' })).toBeInTheDocument();
});

test("Intelligence draws none of detection's cards while it is off: its tab is where it is switched on", async () => {
  await renderAt('#/settings/intelligence', false);
  const panel = await screen.findByRole('tabpanel', { name: 'Detection' });
  expect(
    await within(panel).findByRole('switch', { name: 'Object detection' }),
  ).toBeInTheDocument();
  expect(within(panel).getByRole('region', { name: 'About' })).toBeInTheDocument();
  expect(screen.queryByRole('region', { name: 'Detection status' })).toBeNull();
  expect(screen.queryByRole('region', { name: 'Model' })).toBeNull();
  expect(screen.queryByRole('table', { name: 'Cameras' })).toBeNull();
});

test('with nothing on, the Models tab says so and leads to the Detection tab', async () => {
  await renderAt('#/settings/intelligence/models', false);
  const panel = await screen.findByRole('tabpanel', { name: 'Models' });
  expect(
    await within(panel).findByText('Object detection is off on every camera'),
  ).toBeInTheDocument();
  expect(within(panel).getByRole('button', { name: 'Open Detection' })).toBeInTheDocument();
});

test("Intelligence draws detection's cards while it is on for a camera", async () => {
  await renderAt('#/settings/intelligence', true);
  expect(await screen.findByRole('region', { name: 'Detection status' })).toBeInTheDocument();
  expect(screen.queryByText('Object detection is off on every camera')).toBeNull();
});

test('with plates on and detection off, Intelligence still says where the AI host runs', async () => {
  await renderAt('#/settings/intelligence', false, true);
  expect(await screen.findByRole('region', { name: 'Detection status' })).toBeInTheDocument();
  expect(screen.queryByText('Object detection is off on every camera')).toBeNull();
  expect(screen.queryByRole('region', { name: 'Model' })).toBeNull();
});

test("deleting detection's data says first what of plates goes with it", async () => {
  const user = userEvent.setup();
  await renderAt('#/settings/intelligence/detection', false);
  const panel = await screen.findByRole('tabpanel', { name: 'Detection' });
  await user.click(await within(panel).findByRole('button', { name: "Delete this module's data" }));
  const dialog = await screen.findByRole('dialog');
  expect(
    await within(dialog).findByText('This also removes 4 results of Licence plates.'),
  ).toBeInTheDocument();
});

test('a saved Sources list of our detector says detection is off, in one line', () => {
  render(
    <PickGroup
      title="Sources"
      allWords="All sources"
      pick={{ include: ['server_analytics'], leaveOut: [] }}
      options={[{ value: 'server_analytics', label: 'Bullseye' }]}
      onChange={() => undefined}
      note="Object detection is off on every camera, so this source finds nothing new."
    />,
  );
  expect(
    screen.getByText('Object detection is off on every camera, so this source finds nothing new.'),
  ).toBeInTheDocument();
});
