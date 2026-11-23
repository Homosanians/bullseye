import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { ModuleInfo, SettingValue } from '../../api/types';
import { App } from '../../App';
import { LiveSocketContext } from '../../video/context';
import { createMockLiveSocket } from '../../video/mockLive';
import { differingCameras } from './CamerasThatDiffer';
import type { SettingsScope } from './useSettingsScope';

/*
 * A module's tab, Cameras that differ (module settings tabs, Task 3): the cameras holding a value
 * of their own of the module's settings, its switch included, each a link to its block in the
 * camera's panel; and that block's link back to the tab.
 */

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

/** The app at `hash`, after `prepare` stored values; the cameras in `hang` are never read. */
async function renderApp(
  hash: string,
  prepare?: (api: ApiClient) => Promise<unknown>,
  hang: readonly string[] = [],
  change?: (module: ModuleInfo) => ModuleInfo,
): Promise<ApiClient> {
  const box = createMockControlPlane(Date.now());
  const fetch: typeof box.fetch = async (input, init) => {
    const get = (init?.method ?? 'GET') === 'GET';
    const camera = /devices\/([^/]+)\/settings$/.exec(input)?.[1];
    if (get && camera !== undefined && hang.includes(camera)) {
      return new Promise<Response>(() => undefined);
    }
    const response = await box.fetch(input, init);
    if (!change || !get || !/\/modules$/.test(input)) return response;
    return Response.json(((await response.json()) as ModuleInfo[]).map(change));
  };
  const api = createApiClient({ fetch });
  await prepare?.(api);
  window.location.hash = hash;
  render(
    <ApiContext value={api}>
      <LiveSocketContext value={createMockLiveSocket}>
        <App />
      </LiveSocketContext>
    </ApiContext>,
  );
  return api;
}

const platesOn = (api: ApiClient) => api.updateSettings({ values: { 'analysis.plates': true } });

const tab = () => screen.findByRole('tabpanel', { name: 'Licence plates' });

/** The table of Cameras that differ, once every camera's layer is read. */
async function differ(panel: HTMLElement) {
  const region = await within(panel).findByRole(
    'region',
    { name: 'Cameras that differ' },
    { timeout: 5000 },
  );
  return within(region).getByRole('table', { name: 'Cameras that differ' });
}

/** Each row's words: the camera, then what it differs in. */
const rowsOf = (table: HTMLElement) =>
  within(table)
    .getAllByRole('row')
    .slice(1)
    .map((row) =>
      within(row)
        .getAllByRole('cell')
        .map((cell) => cell.textContent),
    );

test('lists cameras with own values', async () => {
  await renderApp('#/settings/intelligence/plates', async (api) => {
    await platesOn(api);
    await api.updateCameraSettings('gate', {
      values: { 'plates.min_confidence': 0.9, 'plates.min_height': 30 },
    });
  });
  const table = await differ(await tab());
  expect(rowsOf(table)).toEqual([['Gate', 'Minimum confidence, Minimum plate height']]);
});

test('counts the switch', async () => {
  await renderApp('#/settings/intelligence/plates', async (api) => {
    await platesOn(api);
    await api.updateCameraSettings('yard', { values: { 'analysis.plates': false } });
  });
  const table = await differ(await tab());
  expect(rowsOf(table)).toEqual([['Yard', 'Licence plates']]);
});

test('follows an unsaved camera draft', async () => {
  const user = userEvent.setup();
  await renderApp('#/settings/intelligence/plates', (api) =>
    api.updateCameraSettings('gate', { values: { 'analysis.plates': true } }),
  );
  const panel = await tab();
  expect(rowsOf(await differ(panel))).toEqual([['Gate', 'Licence plates']]);
  // Ticking Hall gives it its own value, unsaved: its row comes at once; unticking Gate takes its own.
  await user.click(await within(panel).findByRole('checkbox', { name: 'Hall' }));
  expect(rowsOf(await differ(panel))).toEqual([
    ['Gate', 'Licence plates'],
    ['Hall', 'Licence plates'],
  ]);
  await user.click(within(panel).getByRole('checkbox', { name: 'Gate' }));
  expect(rowsOf(await differ(panel))).toEqual([['Hall', 'Licence plates']]);
  expect(screen.getByText(/unsaved change/)).toBeInTheDocument();
});

test('skips cameras not loaded', async () => {
  // Yard's layer is never read: no row for it, and Gate's is still listed.
  await renderApp(
    '#/settings/intelligence/plates',
    async (api) => {
      await platesOn(api);
      await api.updateCameraSettings('gate', { values: { 'plates.min_confidence': 0.9 } });
      await api.updateCameraSettings('yard', { values: { 'plates.min_confidence': 0.8 } });
    },
    ['yard'],
  );
  const table = await differ(await tab());
  expect(rowsOf(table)).toEqual([['Gate', 'Minimum confidence']]);
});

test('skips a camera with no name or no layer yet', async () => {
  const box = createMockControlPlane(Date.now());
  const modules = await createApiClient({ fetch: box.fetch }).listModules();
  const plates = modules.find((module) => module.id === 'plates') as ModuleInfo;
  const own: SettingValue = {
    path: 'plates.min_confidence',
    value: 0.9,
    source: 'camera',
  } as SettingValue;
  const scope = (loaded: boolean) =>
    ({
      settings: loaded ? { revision: 1, values: [own] } : null,
      draft: {},
      stored: (path: string) => (path === own.path ? own : undefined),
    }) as unknown as SettingsScope;
  const cameras = new Map([
    ['gate', scope(true)],
    ['gone', scope(true)],
    ['yard', scope(false)],
  ]);
  const names = new Map([
    ['gate', 'Gate'],
    ['yard', 'Yard'],
  ]);
  expect(differingCameras(plates, cameras, names)).toEqual([
    { camera: 'gate', name: 'Gate', labels: ['Minimum confidence'] },
  ]);
});

test('draws nothing when none differ', async () => {
  await renderApp('#/settings/intelligence/plates', platesOn);
  const panel = await tab();
  await within(panel).findByRole('region', { name: 'Settings' });
  await within(panel).findByRole('region', { name: 'Cameras' });
  expect(within(panel).queryByRole('region', { name: 'Cameras that differ' })).toBeNull();
});

test('camera link lands on the block', async () => {
  await renderApp('#/settings/intelligence/plates', async (api) => {
    await platesOn(api);
    await api.updateCameraSettings('gate', { values: { 'plates.min_confidence': 0.9 } });
  });
  const table = await differ(await tab());
  expect(within(table).getByRole('link', { name: 'Gate' })).toHaveAttribute(
    'href',
    '#/settings/cameras/gate/settings/plates',
  );
  cleanup();

  await renderApp('#/settings/cameras/gate/settings/plates', async (api) => {
    await platesOn(api);
  });
  const heading = await screen.findByRole('heading', { name: 'Licence plates', level: 3 });
  await waitFor(() => {
    expect(heading).toHaveFocus();
  });
  expect(heading.closest('[data-module-block="plates"]')).not.toBeNull();
});

test("a camera the module is off for leads to its box in the tab's Cameras", async () => {
  // Yard's own value turns plates off there: its panel has no plates block to land on.
  const user = userEvent.setup();
  await renderApp('#/settings/intelligence/plates', async (api) => {
    await platesOn(api);
    await api.updateCameraSettings('yard', { values: { 'analysis.plates': false } });
  });
  const panel = await tab();
  const link = within(await differ(panel)).getByRole('link', { name: 'Yard' });
  expect(link).toHaveAttribute('href', '#/settings/intelligence/plates');
  await user.click(link);
  const cameras = within(panel).getByRole('region', { name: 'Cameras' });
  expect(within(cameras).getByRole('checkbox', { name: 'Yard' })).toHaveFocus();
  expect(window.location.hash).toBe('#/settings/intelligence/plates');
});

test('a module with blocks in two groups lands on the one holding the camera’s own value', async () => {
  // Plates given a second block, in Events, of Minimum confidence; Gate's own value is its plate
  // height, which only the Detection block holds.
  const twoBlocks = (module: ModuleInfo): ModuleInfo =>
    module.id === 'plates'
      ? {
          ...module,
          contributes: {
            ...module.contributes,
            settings: [
              ...module.contributes.settings,
              {
                target: 'camera.events',
                title: 'Licence plates',
                order: 100,
                rows: ['plates.min_confidence'],
              },
            ],
          },
        }
      : module;
  await renderApp(
    '#/settings/cameras/gate/settings/plates',
    async (api) => {
      await platesOn(api);
      await api.updateCameraSettings('gate', { values: { 'plates.min_height': 30 } });
    },
    [],
    twoBlocks,
  );
  const detection = await screen.findByRole('region', { name: 'Detection' });
  const heading = await within(detection).findByRole('heading', {
    name: 'Licence plates',
    level: 3,
  });
  await waitFor(() => {
    expect(heading).toHaveFocus();
  });
  expect(document.querySelectorAll('[data-module-block="plates"]')).toHaveLength(2);
});

test('links to the module tab', async () => {
  await renderApp('#/settings/cameras/gate/settings', platesOn);
  const detection = await screen.findByRole('region', { name: 'Detection' });
  const links = await within(detection).findByRole('group', {
    name: 'Licence plates for all cameras',
  });
  const link = within(links).getByRole('link', { name: 'All cameras' });
  expect(link).toHaveAttribute('href', '#/settings/intelligence/plates');
  // No arrow after a link's words (DS README rule 25).
  expect(link.textContent).toBe('All cameras');
});
