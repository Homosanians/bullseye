import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext, useApi } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { settingDefault } from '../../api/settingDefaults';
import {
  PERMISSIONS,
  PROBLEM_CAMERA_UNREACHABLE,
  PROBLEM_PTZ_BUSY,
  type Device,
  type PtzAction,
  type Zone,
} from '../../api/types';
import {
  STILL_AT_HEADER,
  StillLoader,
  StillLoaderContext,
  type StillFetch,
} from '../../search/stills';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { formatClock } from '../../time/boxTime';
import { CameraPanel } from '../settings/CameraPanel';
import { useSettingsScope } from '../settings/useSettingsScope';
import { PICTURE_LATE, pictureWords, wakeText, ZONE_PICTURE_WAIT_MS } from './ZoneEditor';

/*
 * The zone editor in a camera's side panel. The mocked box gives `gate` a zone "Gate" (its day one
 * rule's filter refers to it) and an object mask "Street" (vehicles, 5 %); every other camera has
 * none, and `yard` has PTZ.
 */

vi.setConfig({ testTimeout: 20_000 });

const VIEWER = {
  ...ADMIN_ME,
  id: 'ann',
  name: 'Ann',
  isAdmin: false,
  level: 'viewOnly' as const,
  permissions: PERMISSIONS.filter((one) => one !== 'editDeviceSettings'),
};

function Panel({ device }: { device: Device }) {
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

/** The mocked box has no pictures to give: every snapshot is missing. */
const noPictures = new StillLoader({
  fetch: () => Promise.resolve(new Response(null, { status: 404 })),
});

async function openPanel(
  cameraId: string,
  options: {
    viewer?: boolean;
    before?: (client: ApiClient) => Promise<unknown>;
    stills?: StillLoader;
  } = {},
) {
  const box = createMockControlPlane();
  const puts: Zone[][] = [];
  /** What each write of the camera's settings sent, in order. */
  const settingWrites: unknown[] = [];
  const fetch: Fetch = (input, init) => {
    const method = init?.method ?? 'GET';
    const body: unknown = JSON.parse(typeof init?.body === 'string' ? init.body : 'null');
    if (method === 'PUT' && input.endsWith(`devices/${cameraId}/zones`)) puts.push(body as Zone[]);
    if (method !== 'GET' && input.endsWith(`devices/${cameraId}/settings`)) {
      settingWrites.push(body);
    }
    return box.fetch(input, init);
  };
  const client = createApiClient({ fetch });
  await options.before?.(client);
  const device = (await client.listDevices()).find((one) => one.id === cameraId);
  if (!device) throw new Error(`no camera ${cameraId}`);
  render(
    <ApiContext value={client}>
      <AsAdmin me={options.viewer ? VIEWER : ADMIN_ME}>
        <StillLoaderContext value={options.stills ?? noPictures}>
          <Panel device={device} />
        </StillLoaderContext>
      </AsAdmin>
    </ApiContext>,
  );
  const user = userEvent.setup();
  const panel = await screen.findByRole('complementary', { name: device.name });
  return { user, panel, puts, settingWrites, client, box };
}

afterEach(() => {
  vi.useRealTimers();
});

async function openZones(cameraId: string, options: Parameters<typeof openPanel>[1] = {}) {
  const opened = await openPanel(cameraId, options);
  await opened.user.click(within(opened.panel).getByRole('tab', { name: 'Zones' }));
  const zones = await within(opened.panel).findByRole('region', { name: 'Zones' });
  const picture = await within(zones).findByRole('group', { name: 'Zones on the picture' });
  return { ...opened, zones, picture };
}

async function choose(user: ReturnType<typeof userEvent.setup>, zones: HTMLElement, name: string) {
  await user.click(
    within(within(zones).getByRole('group', { name: 'Choose a zone' })).getByRole('button', {
      name,
    }),
  );
}

test('the zones of the camera are drawn with their names', async () => {
  const { picture } = await openZones('gate');
  expect(within(picture).getByText('Gate')).toBeInTheDocument();
  expect(within(picture).getByText('Street')).toBeInTheDocument();
  // The chosen zone's corners are handles a finger can take, named for the zone.
  expect(within(picture).getAllByRole('button', { name: /^Corner \d of Gate$/ })).toHaveLength(4);
});

test('a zone lists the filters that use it and makes a filter for itself', async () => {
  const { user, zones } = await openZones('gate');
  await choose(user, zones, 'Gate');
  // A zone carries no labels or hours; the filters that refer to it say what matters.
  const usedBy = await within(zones).findByTestId('zone-used-by');
  expect(within(usedBy).getByRole('link', { name: 'Gate' })).toHaveAttribute(
    'href',
    '#/events?filter=rule-gate',
  );
  expect(within(zones).queryByRole('group', { name: 'Look for' })).toBeNull();
  expect(within(zones).queryByRole('radiogroup', { name: 'Schedule' })).toBeNull();
  await user.click(within(usedBy).getByRole('button', { name: 'Make a filter for this zone' }));
  expect(window.location.hash).toBe(
    '#/events?newFilterCamera=gate&newFilterZone=zone-gate&newFilterName=Gate',
  );

  // An object mask hides the types ticked, every type when none; it is used by no filter.
  await choose(user, zones, 'Street');
  expect(within(zones).queryByTestId('zone-used-by')).toBeNull();
  const hides = within(zones).getByRole('group', { name: 'Hides' });
  expect(within(hides).getByRole('checkbox', { name: 'Vehicle' })).toBeChecked();
  expect(within(hides).getByRole('checkbox', { name: 'Person' })).not.toBeChecked();
});

test('a filter is made only once the zone edits are saved, so none is dropped on the way', async () => {
  const { user, zones } = await openZones('gate');
  await choose(user, zones, 'Street');
  await user.type(within(zones).getByRole('textbox', { name: 'Name' }), ' 2');
  await choose(user, zones, 'Gate');
  const usedBy = await within(zones).findByTestId('zone-used-by');
  expect(
    within(usedBy).getByText('Save your zone changes to make a filter for this zone.'),
  ).toBeInTheDocument();
  expect(within(usedBy).queryByRole('button', { name: 'Make a filter for this zone' })).toBeNull();
});

test('a save that leaves filters without their zone asks first, and Keep editing saves nothing', async () => {
  const { user, zones, panel, puts } = await openZones('gate');
  await choose(user, zones, 'Gate');
  await user.click(within(zones).getByRole('radio', { name: 'Object mask' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  const dialog = await screen.findByRole('dialog', { name: 'Filters use this zone' });
  expect(dialog).toHaveTextContent('1 filter uses a zone this save removes or makes a mask.');
  await user.click(within(dialog).getByRole('button', { name: 'Keep editing' }));
  expect(puts).toHaveLength(0);
  expect(within(panel).getByText('1 unsaved change')).toBeInTheDocument();

  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Filters use this zone' })).getByRole(
      'button',
      { name: 'Save anyway' },
    ),
  );
  await waitFor(() => {
    expect(puts).toHaveLength(1);
  });
  expect(puts[0]?.[0]?.kind).toBe('object_mask');
});

test('a new zone is saved before a filter can be made for it', async () => {
  const { user, zones } = await openZones('porch');
  await user.click(within(zones).getByRole('button', { name: 'Add zone' }));
  const usedBy = await within(zones).findByTestId('zone-used-by');
  expect(within(usedBy).getByText('Save the zone to make a filter for it.')).toBeInTheDocument();
  expect(within(usedBy).queryByRole('button', { name: 'Make a filter for this zone' })).toBeNull();
});

test('the zones have no save of their own: the panel save bar is the one save', async () => {
  const { user, zones, panel } = await openZones('gate');
  await choose(user, zones, 'Gate');
  await user.type(within(zones).getByRole('textbox', { name: 'Name' }), ' 2');
  expect(within(zones).queryByRole('button', { name: 'Save' })).toBeNull();
  expect(within(zones).queryByRole('button', { name: 'Cancel' })).toBeNull();
  // The edited list is one unsaved change of the panel.
  expect(within(panel).getByText('1 unsaved change')).toBeInTheDocument();
  expect(within(panel).getAllByRole('button', { name: 'Save' })).toHaveLength(1);
});

test('one save writes the zones and the camera values together', async () => {
  const { user, zones, panel, puts, settingWrites } = await openZones('gate');
  await choose(user, zones, 'Gate');
  const name = within(zones).getByRole('textbox', { name: 'Name' });
  await user.clear(name);
  await user.type(name, 'Front gate');
  const smallest = await within(panel).findByRole('spinbutton', { name: 'Smallest object' });
  await user.clear(smallest);
  await user.type(smallest, '6');
  expect(within(panel).getByText('2 unsaved changes')).toBeInTheDocument();

  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(settingWrites).toHaveLength(1);
  });
  // The whole list, the unchanged zone with it, and the camera's value.
  expect(puts).toHaveLength(1);
  expect(puts[0]?.map((zone) => zone.name)).toEqual(['Front gate', 'Street']);
  expect(settingWrites[0]).toMatchObject({ values: { 'detection.min_box_height': 6 } });
  // Saved: nothing is left to save.
  await waitFor(() => {
    expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
  });
});

test('a refused zone keeps the camera values staged and is said at its field', async () => {
  const { user, zones, panel, puts, settingWrites } = await openZones('gate');
  await choose(user, zones, 'Gate');
  await user.clear(within(zones).getByRole('textbox', { name: 'Name' }));
  const smallest = await within(panel).findByRole('spinbutton', { name: 'Smallest object' });
  await user.clear(smallest);
  await user.type(smallest, '6');

  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(puts).toHaveLength(1);
  });
  expect(puts[0]?.map((zone) => zone.name)).toEqual(['', 'Street']);
  // The server's refusal is said at the field it is about, which takes the focus.
  const refused = within(zones).getByRole('textbox', { name: 'Name' });
  await waitFor(() => {
    expect(refused).toHaveAccessibleDescription(/A name is 1 to \d+ characters\./);
  });
  expect(refused).toHaveAttribute('aria-invalid', 'true');
  await waitFor(() => {
    expect(refused).toHaveFocus();
  });
  // The camera's value was not sent and is still to save.
  expect(settingWrites).toHaveLength(0);
  expect(within(panel).getByText('2 unsaved changes')).toBeInTheDocument();
  expect(within(panel).getByRole('spinbutton', { name: 'Smallest object' })).toHaveValue(6);

  await user.type(refused, 'Front gate');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(settingWrites).toHaveLength(1);
  });
  expect(puts[1]?.map((zone) => zone.name)).toEqual(['Front gate', 'Street']);
});

test('a refused zone saved from the settings tab opens the zones tab at its field', async () => {
  const { user, zones, panel, puts } = await openZones('gate');
  await choose(user, zones, 'Gate');
  await user.clear(within(zones).getByRole('textbox', { name: 'Name' }));
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  await user.click(await within(panel).findByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(puts).toHaveLength(1);
  });
  expect(await within(panel).findByRole('tab', { name: 'Zones' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  await waitFor(() => {
    expect(within(panel).getByRole('textbox', { name: 'Name' })).toHaveFocus();
  });
});

test('discard restores the saved zones', async () => {
  const { user, zones, picture, panel } = await openZones('gate');
  await choose(user, zones, 'Gate');
  const name = within(zones).getByRole('textbox', { name: 'Name' });
  await user.clear(name);
  await user.type(name, 'Porch');
  await user.click(within(zones).getByRole('button', { name: 'Add zone' }));
  expect(within(picture).getByText('Porch')).toBeInTheDocument();
  await user.click(within(panel).getByRole('button', { name: 'Discard' }));
  expect(within(picture).getByText('Gate')).toBeInTheDocument();
  expect(within(picture).queryByText('Porch')).toBeNull();
  expect(within(picture).queryByText('Zone 3')).toBeNull();
  expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
  // Discard went with the edits: the focus is not left on the page's body.
  await waitFor(() => {
    expect(document.body).not.toHaveFocus();
  });
  await choose(user, zones, 'Gate');
  expect(within(zones).getByRole('textbox', { name: 'Name' })).toHaveValue('Gate');
});

test('a viewer does not see the zones tab', async () => {
  const { panel } = await openPanel('gate', { viewer: true });
  expect(within(panel).getByRole('tab', { name: 'Overview' })).toBeInTheDocument();
  expect(within(panel).queryByRole('tab', { name: 'Zones' })).toBeNull();
});

test('a zone minimum size is saved with the zone and empty means the camera value', async () => {
  const { user, zones, panel, puts } = await openZones('gate');
  await choose(user, zones, 'Street');
  const street = within(zones).getByRole('spinbutton', { name: 'Ignore objects smaller than' });
  expect(street).toHaveValue(5);
  await user.clear(street);
  // Empty: the camera's own value, which the field says.
  expect(street).toHaveAttribute('placeholder', expect.stringContaining('3'));

  await choose(user, zones, 'Gate');
  const gate = within(zones).getByRole('spinbutton', { name: 'Ignore objects smaller than' });
  expect(gate).toHaveValue(null);
  await user.type(gate, '4');

  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(puts).toHaveLength(1);
  });
  expect(puts[0]?.map((zone) => [zone.name, zone.minBoxHeight])).toEqual([
    ['Gate', 4],
    ['Street', null],
  ]);
});

/** Has the camera's capabilities say whether it has a home to go to. */
function offerHome(client: ApiClient, goHome: boolean) {
  const real = client.getPtzCapabilities.bind(client);
  vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => {
    const caps = await real(id);
    return { ...caps, offer: { ...caps.offer, goHome }, home: { ...caps.home, supported: goHome } };
  });
}

const AT_HOME: PtzAction = {
  ok: true,
  verified: true,
  note: 'The camera went home and is at its home position.',
  preset: null,
  position: { pan: 0, tilt: 0, zoom: 0 },
  superseded: false,
  method: null,
};

/** Pictures whose keyframe is at `frame.at`, as the box says it in its header. */
function picturesAt(frame: { at: number }) {
  const asked: string[] = [];
  const fetch: StillFetch = (url) => {
    asked.push(url);
    return Promise.resolve({
      status: 200,
      headers: { get: (name: string) => (name === STILL_AT_HEADER ? String(frame.at) : null) },
      blob: () => Promise.resolve(new Blob(['jpeg'])),
    });
  };
  return { loader: new StillLoader({ fetch }), asked };
}

/** The old waiting line: the wait is the go home button's spinner now (README rule 24). */
const TAKING = /Taking the picture/;

/**
 * The go home button's name: its words, then how long it can take (one segment, 60 s by default,
 * and 30 s), which is also on its tooltip, so the spinner loses nothing the old line said.
 */
const GO_HOME_NAME = 'Go home and take the picture, up to 90 s';

/** Has the box's clock run `offsetMs` ahead of this browser's (behind when negative). */
function boxClock(client: ApiClient, offsetMs: number) {
  const real = client.getBoxTime.bind(client);
  vi.spyOn(client, 'getBoxTime').mockImplementation(async () => ({
    ...(await real()),
    now: new Date(Date.now() + offsetMs).toISOString(),
  }));
  return () => Date.now() + offsetMs;
}

test.each([
  ['the same as', 0],
  ['2 min ahead of', 120_000],
  ['2 min behind', -120_000],
])(
  'go home waits for a picture recorded at home on the box clock, %s the browser',
  async (_words, offsetMs) => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const frame = { at: 0 };
    const { loader, asked } = picturesAt(frame);
    let goHome: ReturnType<typeof vi.fn> | null = null;
    let boxNow = () => Date.now();
    const { zones, panel, user } = await openZones('yard', {
      stills: loader,
      before: (client) => {
        offerHome(client, true);
        boxNow = boxClock(client, offsetMs);
        frame.at = boxNow() - 120_000;
        goHome = vi.spyOn(client, 'goPtzHome').mockResolvedValue(AT_HOME) as never;
        return Promise.resolve();
      },
    });
    const smallest = await within(panel).findByRole('spinbutton', { name: 'Smallest object' });
    await user.click(await within(zones).findByRole('button', { name: GO_HOME_NAME }));
    expect(goHome).toHaveBeenCalledWith('yard');
    expect(within(zones).queryByText(TAKING)).toBeNull();
    expect(within(zones).getByRole('button', { name: GO_HOME_NAME })).toHaveAttribute(
      'aria-disabled',
      'true',
    );
    expect(within(zones).getByRole('button', { name: GO_HOME_NAME })).toHaveAttribute(
      'title',
      expect.stringMatching(/up to 90 s$/) as string,
    );

    // The newest closed segment ends a little before the move, on the box's clock: the picture is
    // asked again later, and a render of the panel in the meantime does not put that off.
    frame.at = boxNow() - 5_000;
    const before = asked.length;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_000);
    });
    await user.type(smallest, '1');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1_200);
    });
    await waitFor(() => {
      expect(asked.length).toBeGreaterThan(before);
    });
    expect(within(zones).getByRole('button', { name: GO_HOME_NAME })).toHaveAttribute(
      'aria-disabled',
      'true',
    );

    // A segment recorded at home has closed: its picture is shown, and its time is said.
    frame.at = boxNow() + 1_000;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(3_000);
    });
    expect(
      await within(zones).findByText(
        `Picture taken at home at ${formatClock(frame.at, { seconds: true })}.`,
      ),
    ).toBeInTheDocument();
    expect(within(zones).queryByText(TAKING)).toBeNull();
    expect(within(zones).getByRole('button', { name: GO_HOME_NAME })).not.toHaveAttribute(
      'aria-disabled',
    );
  },
);

test('a camera that does not answer the move says so', async () => {
  const { zones, user } = await openZones('yard', {
    before: (client) => {
      offerHome(client, true);
      vi.spyOn(client, 'goPtzHome').mockRejectedValue(
        new ApiError({ type: PROBLEM_CAMERA_UNREACHABLE, title: 'Unreachable', status: 504 }),
      );
      return Promise.resolve();
    },
  });
  await user.click(await within(zones).findByRole('button', { name: GO_HOME_NAME }));
  expect(await within(zones).findByText('The camera did not answer the move.')).toBeInTheDocument();
  expect(within(zones).queryByText(TAKING)).toBeNull();
});

test('a camera another user controls is said where the go home button is', async () => {
  const { zones, user } = await openZones('yard', {
    before: (client) => {
      offerHome(client, true);
      vi.spyOn(client, 'goPtzHome').mockRejectedValue(
        new ApiError({ type: PROBLEM_PTZ_BUSY, title: 'Busy', status: 409, heldBy: 'person' }),
      );
      return Promise.resolve();
    },
  });
  await user.click(await within(zones).findByRole('button', { name: GO_HOME_NAME }));
  expect(
    await within(zones).findByText('Another user is controlling this camera'),
  ).toBeInTheDocument();
  expect(within(zones).queryByText(TAKING)).toBeNull();
});

test('a camera that did not go home says why', async () => {
  const { zones, user } = await openZones('yard', {
    before: (client) => {
      offerHome(client, true);
      vi.spyOn(client, 'goPtzHome').mockResolvedValue({
        ...AT_HOME,
        ok: false,
        verified: false,
        note: 'The camera did not take the command.',
      });
      return Promise.resolve();
    },
  });
  await user.click(await within(zones).findByRole('button', { name: GO_HOME_NAME }));
  expect(
    await within(zones).findByText('The camera did not take the command.'),
  ).toBeInTheDocument();
  expect(within(zones).queryByText(TAKING)).toBeNull();
});

test('a ptz camera without a home says so where the go home button is', async () => {
  const { zones } = await openZones('yard', {
    before: (client) => {
      offerHome(client, false);
      return Promise.resolve();
    },
  });
  const button = await within(zones).findByRole('button', { name: GO_HOME_NAME });
  await waitFor(() => {
    expect(button).toBeDisabled();
  });
  expect(button).toHaveAccessibleDescription(
    'This camera has no home position, so the picture cannot be taken there.',
  );
});

/** The camera's capabilities say it has no way home: it can't say where it points and its own home did not pass. */
function noWayHome(client: ApiClient) {
  const real = client.getPtzCapabilities.bind(client);
  vi.spyOn(client, 'getPtzCapabilities').mockImplementation(async (id) => {
    const caps = await real(id);
    return {
      ...caps,
      noWayHome: true,
      offer: { ...caps.offer, goHome: false },
      home: { ...caps.home, supported: false },
    };
  });
}

test('a camera with no way home says it goes home by itself and when its zones resume', async () => {
  const { zones } = await openZones('yard', {
    before: async (client) => {
      await client.updateCameraSettings('yard', { values: { 'ptz.return_home_after': 120 } });
      noWayHome(client);
    },
  });
  const button = await within(zones).findByRole('button', { name: GO_HOME_NAME });
  await waitFor(() => {
    expect(button).toBeDisabled();
  });
  expect(button).toHaveAccessibleDescription(/goes home by itself, as set up in its own app/);
  expect(button).toHaveAccessibleDescription(
    /resume once it has been left alone for its Return home after idle time/,
  );
  expect(zones).not.toHaveTextContent('has no home position');
  expect(zones).not.toHaveTextContent(/stay paused after every move/);
});

test('a camera with no way home and no idle time warns that its zones stay paused for 5 minutes after every move', async () => {
  const { zones } = await openZones('yard', {
    before: (client) => {
      noWayHome(client);
      return Promise.resolve();
    },
  });
  const button = await within(zones).findByRole('button', { name: GO_HOME_NAME });
  await waitFor(() => {
    expect(button).toHaveAccessibleDescription(
      /set it to the camera’s own return time\. Until then Bullseye counts it home only after 5 minutes with no move/,
    );
  });
});

test('a ptz camera shows the home view note and the away alerts switch off by default', async () => {
  const { zones, panel } = await openZones('yard');
  expect(
    await within(panel).findByText(
      'Zones belong to the home view: use Go home and take the picture before drawing. Away from home, zones and masks pause; detection continues.',
    ),
  ).toBeInTheDocument();
  const away = await within(panel).findByRole('switch', {
    name: 'Alert on the whole picture while away from home',
  });
  expect(away).not.toBeChecked();
  // No zones for each preset, and nothing that hints at them.
  expect(within(panel).queryByText(/preset/i)).toBeNull();
  expect(zones).toBeInTheDocument();
});

test('a camera without ptz has no home view note', async () => {
  const { panel } = await openZones('gate');
  await within(panel).findByRole('slider', { name: 'Wake sensitivity' });
  expect(within(panel).queryByText(/home view/)).toBeNull();
  expect(
    within(panel).queryByRole('switch', {
      name: 'Alert on the whole picture while away from home',
    }),
  ).toBeNull();
});

test('saving a first zone on a detecting camera says nothing about alerts', async () => {
  const { panel, zones, user } = await openZones('porch', {
    before: (client) =>
      client.updateCameraSettings('porch', { values: { 'detection.enabled': true } }),
  });
  // Zones are places: no zone, or a first one, changes what notifies.
  await within(zones).findByRole('button', { name: 'Add zone' });
  expect(within(panel).queryByText(/alert/i)).toBeNull();
  await user.click(within(zones).getByRole('button', { name: 'Add zone' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  // The Save that went with the zones leaves the focus in the panel, not on the page's body.
  await waitFor(() => {
    expect(document.body).not.toHaveFocus();
  });
  expect(within(panel).queryByText(/whole picture alerts/)).toBeNull();
});

test('a picture that never comes ends its loading with words, on a camera with no home', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const silent = new StillLoader({ fetch: () => new Promise<never>(() => undefined) });
  const { picture } = await openZones('yard', { stills: silent });
  // While it comes the box says nothing (README rule 24).
  expect(within(picture).queryByText(/Loading/)).toBeNull();
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ZONE_PICTURE_WAIT_MS);
  });
  expect(within(picture).getByText(PICTURE_LATE)).toBeInTheDocument();
});

test('a camera with no picture says why', async () => {
  const { picture } = await openZones('gate');
  expect(
    await within(picture).findByText(pictureWords({ kind: 'none', reason: 'no-recording' }, false)),
  ).toBeInTheDocument();
});

test('the wake sensitivity is the camera setting that wakes the detector', async () => {
  const { panel } = await openZones('gate');
  const slider = await within(panel).findByRole('slider', { name: 'Wake sensitivity' });
  expect(slider).toHaveValue('50');
  // The track and its value only: no end captions; the direction is read out with the value.
  expect(slider).toHaveAttribute('aria-valuetext', wakeText(50));
  expect(within(panel).queryByText('Low', { exact: true })).toBeNull();
  expect(within(panel).queryByText('High', { exact: true })).toBeNull();
  // The box motion's event sensitivity is not here.
  expect(within(panel).queryByText(/event sensitivity/i)).toBeNull();
});
