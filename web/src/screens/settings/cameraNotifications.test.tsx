import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { Device, Me } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { CameraNotificationRows } from './CameraNotifications';

vi.setConfig({ testTimeout: 20_000 });

const VIEWER: Me = { ...ADMIN_ME, id: 'ann', name: 'Ann', isAdmin: false };

afterEach(() => {
  window.location.hash = '';
});

async function setup(as?: 'view') {
  const box = createMockControlPlane(Date.now(), as ? { as } : {});
  const api = createApiClient({ fetch: box.fetch });
  const devices = await api.listDevices();
  const gate = devices.find((one) => one.id === 'gate');
  if (!gate) throw new Error('no gate');
  return { api, me: as ? VIEWER : ADMIN_ME, gate };
}

function show(device: Device, harness: Awaited<ReturnType<typeof setup>>) {
  return render(
    <ApiContext value={harness.api}>
      <AsAdmin me={harness.me}>
        <CameraNotificationRows device={device} />
      </AsAdmin>
    </ApiContext>,
  );
}

const camera = (id: string) => ({
  version: 1,
  all: [{ kind: 'camera' as const, include: [id], leaveOut: [] }],
});

/** The rows' names, by the switches they label. */
const names = (list: HTMLElement) =>
  within(list)
    .getAllByRole('switch')
    .map((one) => one.getAttribute('aria-labelledby'))
    .map((id) => document.getElementById(id ?? '')?.textContent);

test("a camera lists what can notify about it, as the box reads it: its own filters, every camera's, offline and back online", async () => {
  const harness = await setup();
  await harness.api.createFilter({
    name: 'Gate cars',
    visibility: 'private',
    conditions: camera('gate'),
  });
  await harness.api.createFilter({
    name: 'Yard only',
    visibility: 'private',
    conditions: camera('yard'),
  });
  const { container } = show(harness.gate, harness);

  const box = await screen.findByRole('list', { name: 'Bullseye' });
  // Camera offline, back online and the camera health notices are about a camera; the box-wide notices are not.
  expect(names(box)).toEqual([
    'Camera offline',
    'Camera back online',
    'Camera stream down',
    'Camera stream back',
    'Camera stream keeps dropping',
    'Camera stream steady again',
    'Recording low quality only',
    'Recording full quality again',
    'Recording has gaps',
    'Recording without gaps again',
  ]);
  expect(names(await screen.findByRole('list', { name: 'Mine' }))).toEqual(['Gate cars']);
  expect(names(screen.getByRole('list', { name: 'System' }))).toContain('All events');
  const words = container.textContent;
  expect(words).not.toContain('Yard only');
  expect(words).not.toContain('Storage problem');
  expect(words).not.toContain('Cameras down together');
  // The words of Events › Notifications: the urgency, or Off.
  expect(words).toContain('Off');
  expect(words).not.toMatch(/[·›]|system:/);
});

test('the switch subscribes as on Events › Notifications, and a row opens its panel there', async () => {
  const harness = await setup();
  const made = await harness.api.createFilter({
    name: 'Gate cars',
    visibility: 'private',
    conditions: camera('gate'),
  });
  show(harness.gate, harness);
  const user = userEvent.setup();

  const mine = await screen.findByRole('list', { name: 'Mine' });
  await user.click(within(mine).getByRole('switch', { name: 'Gate cars' }));
  await waitFor(async () => {
    expect((await harness.api.listMySubscriptions()).map((one) => one.filterId)).toContain(made.id);
  });
  expect(within(mine).getByRole('listitem')).toHaveTextContent('Normal');

  await user.click(within(mine).getByRole('button', { name: /^Gate cars/ }));
  expect(window.location.hash).toBe(`#/events/notifications?filter=${made.id}`);
});

test('an administrator reads how many other people each one notifies; anyone else does not', async () => {
  const harness = await setup();
  const offline = (await harness.api.listFilters()).filters.find(
    (one) => one.builtIn === 'system:camera_offline',
  );
  if (!offline) throw new Error('no camera offline');
  await harness.api.putSubscription({
    userId: 'ann',
    filterId: offline.id,
    channels: null,
    breakSeconds: null,
    quietHours: null,
  });
  show(harness.gate, harness);

  const box = await screen.findByRole('list', { name: 'Bullseye' });
  expect(within(box).getAllByRole('listitem')[0]).toHaveTextContent('1 other person subscribed');

  const viewer = await setup('view');
  const { container } = show(viewer.gate, viewer);
  await within(container).findByRole('list', { name: 'Bullseye' });
  expect(container.textContent).not.toContain('subscribed');
});

test('a camera I left out of the cameras I hear about says so over its rows', async () => {
  const harness = await setup();
  const real = harness.api.listCameraFilters.bind(harness.api);
  vi.spyOn(harness.api, 'listCameraFilters').mockImplementation(async (id) => ({
    ...(await real(id)),
    heard: false,
  }));
  show(harness.gate, harness);

  expect(
    await screen.findByText(/You don't get notifications about Gate: it is left out/),
  ).toBeInTheDocument();
  expect(await screen.findByRole('list', { name: 'Bullseye' })).toBeInTheDocument();
});
