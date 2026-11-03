import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext, useApi } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { settingDefault } from '../api/settingDefaults';
import { PERMISSIONS, type Device, type Zone } from '../api/types';
import { CameraPanel } from './settings/CameraPanel';
import { useSettingsScope } from './settings/useSettingsScope';
import {
  STILL_AT_HEADER,
  StillLoader,
  StillLoaderContext,
  type StillFetch,
} from '../search/stills';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { ZoomStore } from '../video/zoomStore';
import { Live } from './Live';
import { cameraSettingsHref, settingsIn, withSettings } from './liveAddress';
import { CAMERA_SETTINGS } from './live/LiveCameraSettings';
import { HOME_VIEW_NOTE, LAST_PICTURE_NOTE } from './zones/ZoneEditor';
import { ZoneStageHost } from './zones/zoneStage';

/*
 * Camera settings opened from the one-camera view: a gear at the end of the
 * live bar, for admins, opens the camera's panel beside the picture, its tab in the address; on
 * its Zones tab the zones are drawn on the big picture, not in the panel's small box. The mocked
 * box gives `gate` an alert zone "Gate" and an exclusion zone "Street"; `yard` has PTZ.
 */

vi.setConfig({ testTimeout: 20_000 });

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

const VIEWER = {
  ...ADMIN_ME,
  id: 'ann',
  name: 'Ann',
  isAdmin: false,
  level: 'viewOnly' as const,
  permissions: PERMISSIONS.filter((one) => one !== 'editDeviceSettings'),
};

const noPictures = new StillLoader({
  fetch: () => Promise.resolve(new Response(null, { status: 404 })),
});

/** Pictures the box recorded a minute ago. */
const aPicture = new StillLoader({
  fetch: (() =>
    Promise.resolve({
      status: 200,
      headers: {
        get: (name: string) => (name === STILL_AT_HEADER ? String(Date.now() - 60_000) : null),
      },
      blob: () => Promise.resolve(new Blob(['jpeg'])),
    })) satisfies StillFetch,
});

beforeEach(() => {
  // A pointer capture is the browser's; jsdom has none.
  Element.prototype.setPointerCapture = vi.fn();
  Element.prototype.releasePointerCapture = vi.fn();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

async function renderLive(
  hash: string,
  options: {
    viewer?: boolean;
    stills?: StillLoader;
    before?: (client: ApiClient) => Promise<unknown>;
  } = {},
) {
  window.location.hash = hash;
  const box = createMockControlPlane();
  const puts: Zone[][] = [];
  const fetch: Fetch = (input, init) => {
    if ((init?.method ?? 'GET') === 'PUT' && input.endsWith('/zones')) {
      puts.push(JSON.parse(typeof init?.body === 'string' ? init.body : 'null') as Zone[]);
    }
    return box.fetch(input, init);
  };
  const client = createApiClient({ fetch });
  await options.before?.(client);
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext value={client}>
      <AsAdmin me={options.viewer ? VIEWER : ADMIN_ME}>
        <StillLoaderContext value={options.stills ?? noPictures}>
          <LiveSocketContext value={fakeSockets().create}>
            <LiveRoute />
          </LiveSocketContext>
        </StillLoaderContext>
      </AsAdmin>
    </ApiContext>,
  );
  const user = userEvent.setup();
  const figure = await waitFor(() => {
    const found = document.querySelector<HTMLElement>('figure[data-device][data-mode="live"]');
    if (!found) throw new Error('no camera view');
    return found;
  });
  return { user, puts, figure, client };
}

/** Devices' host of the same panel: no camera view around it, the canvas in its small box. */
function PanelOnly({ device }: { device: Device }) {
  const api = useApi();
  const global = useSettingsScope({
    layer: 'global',
    load: () => api.getSettings(),
    update: (request) => api.updateSettings(request),
    ownPaths: [],
    inheritedValue: settingDefault,
  });
  return (
    <CameraPanel
      device={device}
      names={new Map()}
      global={global}
      modal={false}
      onClose={() => undefined}
      onSaved={() => undefined}
      onDirty={() => undefined}
      overview={null}
    />
  );
}

const settingsButton = (figure: HTMLElement) =>
  within(figure).queryByRole('button', { name: CAMERA_SETTINGS });

/** The rectangle a picture's box is laid out at (jsdom lays nothing out). */
function layOut(
  element: Element,
  rect: { left: number; top: number; width: number; height: number },
) {
  vi.spyOn(element, 'getBoundingClientRect').mockReturnValue({
    ...rect,
    x: rect.left,
    y: rect.top,
    right: rect.left + rect.width,
    bottom: rect.top + rect.height,
    toJSON: () => rect,
  });
}

/** Drags the handle by the pointer to a point of the screen. */
function drag(handle: HTMLElement, from: { x: number; y: number }, to: { x: number; y: number }) {
  fireEvent.pointerDown(handle, { pointerId: 1, button: 0, clientX: from.x, clientY: from.y });
  fireEvent.pointerMove(handle, { pointerId: 1, clientX: to.x, clientY: to.y });
  fireEvent.pointerUp(handle, { pointerId: 1, clientX: to.x, clientY: to.y });
}

test('the address keeps the panel tab, and a step of Playback keeps it too', () => {
  expect(cameraSettingsHref('gate', 'zones')).toBe('#/live/gate?settings=zones');
  expect(withSettings('#/live/gate?at=1000', 'streams')).toBe(
    '#/live/gate?at=1000&settings=streams',
  );
  expect(withSettings('#/live/gate?at=1000&settings=zones', null)).toBe('#/live/gate?at=1000');
  expect(settingsIn('gate?settings=zones')).toBe('zones');
  expect(settingsIn('gate?settings=nothing')).toBeNull();
  expect(settingsIn('gate')).toBeNull();
});

test('an admin has camera settings at the end of the live bar, a viewer does not', async () => {
  const admin = await renderLive('#/live/gate');
  expect(settingsButton(admin.figure)).toBeInTheDocument();
});

test('a viewer sees no camera settings button, even from the address', async () => {
  const { figure } = await renderLive('#/live/gate?settings=zones', { viewer: true });
  expect(settingsButton(figure)).toBeNull();
  expect(screen.queryByRole('complementary', { name: 'Gate' })).toBeNull();
});

test('the button opens the camera panel beside the picture and closes it again', async () => {
  const { user, figure } = await renderLive('#/live/gate');
  const button = settingsButton(figure);
  if (!button) throw new Error('no button');
  await user.click(button);
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  expect(window.location.hash).toBe('#/live/gate?settings=overview');
  expect(button).toHaveAttribute('aria-expanded', 'true');
  // The same panel as Devices: its tabs, Zones among them.
  expect(within(panel).getByRole('tab', { name: 'Zones' })).toBeInTheDocument();
  await user.click(button);
  await waitFor(() => {
    expect(screen.queryByRole('complementary', { name: 'Gate' })).toBeNull();
  });
  expect(settingsIn(parseRoute(window.location.hash).path)).toBeNull();
});

test('the panel closes with its close button and with Escape, and the view stays', async () => {
  const { user } = await renderLive('#/live/gate?settings=settings');
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('button', { name: 'Close' }));
  await waitFor(() => {
    expect(screen.queryByRole('complementary', { name: 'Gate' })).toBeNull();
  });
  expect(window.location.hash).toBe('#/live/gate');

  act(() => {
    window.location.hash = '#/live/gate?settings=streams';
  });
  await screen.findByRole('complementary', { name: 'Gate' });
  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('complementary', { name: 'Gate' })).toBeNull();
  });
  // Escape closed the panel, the innermost layer, not the camera view.
  expect(window.location.hash).toBe('#/live/gate');
});

test('a tab chosen is kept in the address, and the address opens on it', async () => {
  const { user } = await renderLive('#/live/gate?settings=overview');
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Streams' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/gate?settings=streams');
  });
  expect(within(panel).getByRole('tab', { name: 'Streams' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
});

test('on the zones tab the zones are drawn on the big picture and not in the panel', async () => {
  const { figure } = await renderLive('#/live/gate?settings=zones');
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  const stage = await within(figure).findByTestId('zone-stage');
  const canvas = await within(stage).findByRole('group', { name: 'Zones on the picture' });
  expect(within(canvas).getByText('Gate')).toBeInTheDocument();
  expect(within(panel).queryByRole('group', { name: 'Zones on the picture' })).toBeNull();
  // The panel keeps the chosen zone's form and the zone list.
  const zones = within(panel).getByRole('region', { name: 'Zones' });
  expect(within(zones).getByRole('group', { name: 'Choose a zone' })).toBeInTheDocument();
  // Devices' link to the full picture is not drawn where the picture already is full.
  expect(within(panel).queryByRole('button', { name: 'Edit on the full picture' })).toBeNull();
});

test('a corner dragged on the big picture saves the same share of the picture as the small box', async () => {
  const { figure, puts, user } = await renderLive('#/live/gate?settings=zones');
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  const stage = await within(figure).findByTestId('zone-stage');
  const canvas = await within(stage).findByRole('group', { name: 'Zones on the picture' });
  // The video's frame on a wide screen, away from the screen's corner.
  layOut(canvas, { left: 200, top: 100, width: 960, height: 540 });
  const corner = within(canvas).getByRole('button', { name: 'Corner 1 of Gate' });
  drag(corner, { x: 300, y: 200 }, { x: 200 + 0.25 * 960, y: 100 + 0.5 * 540 });
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(puts).toHaveLength(1);
  });
  expect(puts[0]?.find((zone) => zone.name === 'Gate')?.points[0]).toEqual({ x: 0.25, y: 0.5 });
});

test('the same point in the small box of the panel is the same share of the picture', async () => {
  // Devices' host: no camera view around the panel, the canvas in its small box.
  const box = createMockControlPlane();
  const puts: Zone[][] = [];
  const client = createApiClient({
    fetch: (input, init) => {
      if ((init?.method ?? 'GET') === 'PUT' && input.endsWith('/zones')) {
        puts.push(JSON.parse(typeof init?.body === 'string' ? init.body : 'null') as Zone[]);
      }
      return box.fetch(input, init);
    },
  });
  const device = (await client.listDevices()).find((one) => one.id === 'gate');
  if (!device) throw new Error('no gate');
  render(
    <ApiContext value={client}>
      <StillLoaderContext value={noPictures}>
        <PanelOnly device={device} />
      </StillLoaderContext>
    </ApiContext>,
  );
  const user = userEvent.setup();
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Zones' }));
  const canvas = await within(panel).findByRole('group', { name: 'Zones on the picture' });
  expect(
    within(panel).getByRole('button', { name: 'Edit on the full picture' }),
  ).toBeInTheDocument();
  layOut(canvas, { left: 1000, top: 300, width: 320, height: 180 });
  const corner = within(canvas).getByRole('button', { name: 'Corner 1 of Gate' });
  drag(corner, { x: 1010, y: 310 }, { x: 1000 + 0.25 * 320, y: 300 + 0.5 * 180 });
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(puts).toHaveLength(1);
  });
  expect(puts[0]?.find((zone) => zone.name === 'Gate')?.points[0]).toEqual({ x: 0.25, y: 0.5 });
  // Devices' small picture leads to the camera view, its panel on the Zones tab.
  await user.click(within(panel).getByRole('button', { name: 'Edit on the full picture' }));
  expect(window.location.hash).toBe('#/live/gate?settings=zones');
});

test.each([
  // Fill (crop): the frame reaches past the box, top and bottom.
  ['cover', { left: 0, top: -31.25, width: 1000, height: 562.5 }],
  // Fit (bars): the frame is inside the box, bars left and right.
  ['contain', { left: 55.56, top: 0, width: 888.89, height: 500 }],
  ['stretch', { left: 0, top: 0, width: 1000, height: 500 }],
] as const)(
  'the canvas over the big picture lies on the video frame drawn under %s',
  (fit, frame) => {
    const store = new ZoomStore();
    store.attach(
      () => ({ width: 1000, height: 500 }),
      () => ({ width: 1600, height: 900 }),
      () => fit,
    );
    render(<ZoneStageHost store={store} onHost={() => undefined} />);
    const inner = screen.getByTestId('zone-stage').firstElementChild as HTMLElement;
    expect(Number.parseFloat(inner.style.left)).toBeCloseTo(frame.left, 1);
    expect(Number.parseFloat(inner.style.top)).toBeCloseTo(frame.top, 1);
    expect(Number.parseFloat(inner.style.width)).toBeCloseTo(frame.width, 1);
    expect(Number.parseFloat(inner.style.height)).toBeCloseTo(frame.height, 1);
  },
);

/** Has the camera's capabilities say it has a home to go to. */
function offerHome(client: ApiClient) {
  const real = client.getPtzCapabilities.bind(client);
  vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => {
    const caps = await real(id);
    return {
      ...caps,
      offer: { ...caps.offer, goHome: true },
      home: { ...caps.home, supported: true },
    };
  });
}

test('a camera with a home position edits on its still, never on the moved live view', async () => {
  const { figure } = await renderLive('#/live/yard?settings=zones', {
    stills: aPicture,
    before: (client) => {
      offerHome(client);
      return Promise.resolve();
    },
  });
  const stage = await within(figure).findByTestId('zone-stage');
  expect(
    await within(stage).findByRole('img', { name: 'The picture of Yard' }),
  ).toBeInTheDocument();
  // Until a picture is taken at home, the note says what the still is.
  expect(within(stage).getByText(LAST_PICTURE_NOTE)).toBeInTheDocument();
  expect(within(stage).queryByText(HOME_VIEW_NOTE)).toBeNull();
});

test('a camera without a home position edits on its live picture', async () => {
  const { figure } = await renderLive('#/live/gate?settings=zones', { stills: aPicture });
  const stage = await within(figure).findByTestId('zone-stage');
  await within(stage).findByRole('group', { name: 'Zones on the picture' });
  // The canvas lets the live video show through: no still is drawn over it, and no note.
  expect(within(stage).queryByRole('img')).toBeNull();
  expect(within(stage).queryByText(LAST_PICTURE_NOTE)).toBeNull();
});

test('a camera with a home position covers its live view until its still comes', async () => {
  const { figure } = await renderLive('#/live/yard?settings=zones', {
    before: (client) => {
      offerHome(client);
      return Promise.resolve();
    },
  });
  const stage = await within(figure).findByTestId('zone-stage');
  const canvas = await within(stage).findByRole('group', { name: 'Zones on the picture' });
  await waitFor(() => {
    expect(canvas).toHaveAttribute('data-covered');
  });
  expect(within(stage).queryByRole('img')).toBeNull();
});
