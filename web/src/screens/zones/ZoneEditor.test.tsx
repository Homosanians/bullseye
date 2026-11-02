import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext, useApi } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { settingDefault } from '../../api/settingDefaults';
import { PERMISSIONS, type Device, type Zone } from '../../api/types';
import { StillLoader, StillLoaderContext } from '../../search/stills';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { CameraPanel } from '../settings/CameraPanel';
import { useSettingsScope } from '../settings/useSettingsScope';

/*
 * The zone editor in a camera's side panel. The mocked box gives `gate` an alert zone "Gate"
 * (person, evenings) and an exclusion zone "Street" (5 %); every other camera has none, and
 * `yard` has PTZ.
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
  options: { viewer?: boolean; before?: (client: ApiClient) => Promise<unknown> } = {},
) {
  const box = createMockControlPlane();
  const puts: Zone[][] = [];
  const fetch: Fetch = (input, init) => {
    if ((init?.method ?? 'GET') === 'PUT' && input.endsWith(`devices/${cameraId}/zones`)) {
      puts.push(JSON.parse(typeof init?.body === 'string' ? init.body : '[]') as Zone[]);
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
        <StillLoaderContext value={noPictures}>
          <Panel device={device} />
        </StillLoaderContext>
      </AsAdmin>
    </ApiContext>,
  );
  const user = userEvent.setup();
  const panel = await screen.findByRole('complementary', { name: device.name });
  return { user, panel, puts, client };
}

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

test('an alert zone shows labels and schedule and an exclusion zone does not', async () => {
  const { user, zones } = await openZones('gate');
  await choose(user, zones, 'Gate');
  const look = within(zones).getByRole('group', { name: 'Look for' });
  expect(within(look).getByRole('checkbox', { name: 'Person' })).toBeChecked();
  expect(within(look).getByRole('checkbox', { name: 'Vehicle' })).not.toBeChecked();
  expect(within(zones).getByRole('radiogroup', { name: 'Schedule' })).toBeInTheDocument();
  // Evenings: the week grid is open, 18:00 on Monday painted, 08:00 not.
  const week = within(zones).getByRole('grid', { name: 'Hours of the week' });
  expect(within(week).getByRole('gridcell', { name: 'Monday 18:00' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  expect(within(week).getByRole('gridcell', { name: 'Monday 08:00' })).toHaveAttribute(
    'aria-selected',
    'false',
  );

  await choose(user, zones, 'Street');
  expect(within(zones).queryByRole('group', { name: 'Look for' })).toBeNull();
  expect(within(zones).queryByRole('radiogroup', { name: 'Schedule' })).toBeNull();
  expect(within(zones).queryByRole('grid', { name: 'Hours of the week' })).toBeNull();
});

test('save sends the whole list and a field error shows at its field', async () => {
  const { user, zones, puts } = await openZones('gate');
  await choose(user, zones, 'Gate');
  const name = within(zones).getByRole('textbox', { name: 'Name' });
  await user.clear(name);
  await user.click(within(zones).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(puts).toHaveLength(1);
  });
  // The whole list, the unchanged zone with it.
  expect(puts[0]?.map((zone) => zone.name)).toEqual(['', 'Street']);
  // The server's refusal is said at the field it is about.
  await waitFor(() => {
    expect(within(zones).getByRole('textbox', { name: 'Name' })).toHaveAccessibleDescription(
      /A name is 1 to \d+ characters\./,
    );
  });
  expect(within(zones).getByRole('textbox', { name: 'Name' })).toHaveAttribute(
    'aria-invalid',
    'true',
  );

  await user.type(within(zones).getByRole('textbox', { name: 'Name' }), 'Front gate');
  await user.click(within(zones).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(puts).toHaveLength(2);
  });
  expect(puts[1]?.map((zone) => zone.name)).toEqual(['Front gate', 'Street']);
  // Saved: nothing is left to save.
  await waitFor(() => {
    expect(within(zones).getByRole('button', { name: 'Save' })).toBeDisabled();
  });
});

test('cancel restores the saved zones', async () => {
  const { user, zones, picture } = await openZones('gate');
  await choose(user, zones, 'Gate');
  const name = within(zones).getByRole('textbox', { name: 'Name' });
  await user.clear(name);
  await user.type(name, 'Porch');
  await user.click(within(zones).getByRole('button', { name: 'Add zone' }));
  expect(within(picture).getByText('Porch')).toBeInTheDocument();
  await user.click(within(zones).getByRole('button', { name: 'Cancel' }));
  expect(within(picture).getByText('Gate')).toBeInTheDocument();
  expect(within(picture).queryByText('Porch')).toBeNull();
  expect(within(picture).queryByText('Zone 3')).toBeNull();
  expect(within(zones).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('a viewer does not see the zones tab', async () => {
  const { panel } = await openPanel('gate', { viewer: true });
  expect(within(panel).getByRole('tab', { name: 'Overview' })).toBeInTheDocument();
  expect(within(panel).queryByRole('tab', { name: 'Zones' })).toBeNull();
});

test('a zone minimum size is saved with the zone and empty means the camera value', async () => {
  const { user, zones, puts } = await openZones('gate');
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

  await user.click(within(zones).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(puts).toHaveLength(1);
  });
  expect(puts[0]?.map((zone) => [zone.name, zone.minBoxHeight])).toEqual([
    ['Gate', 4],
    ['Street', null],
  ]);
});

test('a ptz camera shows the home view note and the away alerts switch off by default', async () => {
  const { zones, panel } = await openZones('yard');
  expect(
    await within(panel).findByText(
      'Zones belong to the home view: refresh the picture while the camera is at home before drawing. Away from home, zone alerts pause; detection continues.',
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

test('a detecting camera without an alert zone says the whole picture alerts', async () => {
  const { panel, zones, user } = await openZones('porch', {
    before: (client) =>
      client.updateCameraSettings('porch', { values: { 'detection.enabled': true } }),
  });
  const line = 'No alert zone yet: the whole picture alerts. Draw one to alert only there.';
  expect(await within(panel).findByText(line)).toBeInTheDocument();
  // A new zone starts as an alert zone in the middle; the line goes once it is saved.
  await user.click(within(zones).getByRole('button', { name: 'Add zone' }));
  await user.click(within(zones).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(within(panel).queryByText(line)).toBeNull();
  });
});

test('the wake sensitivity is the camera setting that wakes the detector', async () => {
  const { panel } = await openZones('gate');
  const slider = await within(panel).findByRole('slider', { name: 'Wake sensitivity' });
  expect(slider).toHaveValue('50');
  // The box motion's event sensitivity is not here.
  expect(within(panel).queryByText(/event sensitivity/i)).toBeNull();
});
