import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { expect, test } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { ReindexJobsPage, Tier2Backlog } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { FACES_MODULE, PLATES_MODULE } from '../../api/mockPhase1f';
import type { ModuleInfo } from '../../api/types';
import { reindexModules } from './Reindex';
import { Settings } from '../Settings';

/*
 * Settings › Intelligence, the tier-2 part: the modules, the background analysis and the
 * backlog, and re-analysing footage (a button to run old footage and events
 * through the analysis).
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

const route = (input: string) => input.replace(/^api\/v1\//, '').replace(/\?.*$/, '');

/**
 * The page on the mock with plates on (globally, or for `cameras` alone); `read` changes a read's
 * answer by its route, and every write is kept. It opens `tab`, the Background analysis tab unless said.
 */
async function renderPage({
  cameras,
  read,
  tab = 'budget',
  faces,
  seed,
}: {
  cameras?: readonly string[];
  read?: (target: string, body: unknown) => unknown;
  tab?: string;
  /** Cameras face recognition is on for, its models catalogued. */
  faces?: readonly string[];
  /** Done on the mock before the page is drawn, such as starting runs. */
  seed?: (api: ApiClient) => Promise<void>;
} = {}) {
  const box = createMockControlPlane(
    Date.now(),
    faces ? { catalogued: [...FACES_MODULE.models] } : {},
  );
  const api = createApiClient({ fetch: box.fetch });
  for (const camera of faces ?? []) {
    await api.updateCameraSettings(camera, { values: { 'analysis.face_recognition': true } });
  }
  if (cameras === undefined) {
    await api.updateSettings({ values: { 'analysis.plates': true } });
  } else {
    for (const camera of cameras) {
      await api.updateCameraSettings(camera, { values: { 'analysis.plates': true } });
    }
  }
  await seed?.(api);
  const writes: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    if (method !== 'GET') {
      writes.push(`${method} ${route(input)} ${typeof init?.body === 'string' ? init.body : ''}`);
    }
    const answer = await box.fetch(input, init);
    if (!read || method !== 'GET' || !answer.ok) return answer;
    const changed = read(route(input), await answer.clone().json());
    return changed === undefined ? answer : Response.json(changed);
  };
  window.location.hash = `#/settings/intelligence/${tab}`;
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return { writes, api };
}

// ---------- The plan's tests ("plates show needs models" is on the Modules page) ----------

test('background analysis shows the backlog with no budget, no held column and no cap', async () => {
  // The hourly cap and the night's budget are gone; work waits only behind live work.
  await renderPage();
  const backlog = await screen.findByRole('region', { name: 'Backlog' });
  const table = await within(backlog).findByRole('table', { name: 'Backlog' });
  const headers = within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent);
  expect(headers.some((text) => text.startsWith('Waiting'))).toBe(true);
  expect(headers.some((text) => text.startsWith('Held'))).toBe(false);
  expect(screen.queryByRole('region', { name: 'Analysis budget' })).toBeNull();
  expect(screen.queryByText(/wait for the budget/)).toBeNull();
});

test('the catch-up says in words how much is left and what can no longer be done', async () => {
  await renderPage({
    read: (target, body) =>
      target === 'tier2/backlog'
        ? {
            ...(body as Tier2Backlog),
            catchUp: [
              { module: PLATES_MODULE.id, objects: 937, hours: 1, noFootage: 2, failed: 0 },
            ],
          }
        : body,
  });

  expect(
    await screen.findByText(
      /Licence plates is describing older footage when Bullseye has time to spare: 937 tracks and 1 hour left\. 2 tracks and hours have no footage left to read\./,
    ),
  ).toBeInTheDocument();
});

test('the second look at skipped moments says how much waits and what it came to', async () => {
  await renderPage({
    read: (target, body) =>
      target === 'tier2/backlog'
        ? {
            ...(body as Tier2Backlog),
            recheck: {
              waiting: 12,
              waitingSeconds: 180,
              looked: 40,
              found: 3,
              footageGone: 2,
              tooMany: 0,
              failed: 0,
            },
          }
        : body,
  });

  expect(
    await screen.findByText(
      /Skipped moments waiting for a second look: 12 \(3 min of footage\)\. 3 detections found later\. 2 moments were deleted before Bullseye could look\./,
    ),
  ).toBeInTheDocument();
});

test("the backlog shows the oldest item's age", async () => {
  await renderPage();
  const backlog = await screen.findByRole('table', { name: 'Backlog' });
  // The mock's oldest waiting job was queued 25 minutes ago.
  const cell = (await within(backlog).findAllByRole('cell', { name: '25 min' }))[0];
  expect(cell).toBeDefined();
  const row = cell?.closest('tr');
  expect(row).not.toBeNull();
  if (!row) return;
  expect(within(row).getByRole('cell', { name: 'Licence plates' })).toBeInTheDocument();
});

test('face recognition has its own backlog rows, named as the module', async () => {
  await renderPage({ faces: ['yard'] });
  const backlog = await screen.findByRole('table', { name: 'Backlog' });
  const cells = await within(backlog).findAllByRole('cell', { name: 'Face recognition' });
  expect(cells).toHaveLength(1);
  const row = cells[0]?.closest('tr');
  expect(row).not.toBeNull();
  if (!row) return;
  expect(within(row).getByRole('cell', { name: 'Yard' })).toBeInTheDocument();
});

// ---------- Re-analyse footage ----------

async function openDialog() {
  const user = userEvent.setup();
  const card = await screen.findByRole('region', { name: 'Re-analyse footage' });
  await user.click(within(card).getByRole('button', { name: 'Re-analyse' }));
  const dialog = await screen.findByRole('dialog', { name: 'Re-analyse footage' });
  return { user, card, dialog };
}

test('re-analysing footage says what will happen, starts a run and closes', async () => {
  const { writes } = await renderPage();
  const { user, card, dialog } = await openDialog();
  // Every camera plates is on for, ticked; the last 24 hours.
  expect(within(dialog).getByRole('checkbox', { name: 'All cameras' })).toBeChecked();
  await user.click(within(dialog).getByRole('button', { name: 'Next' }));
  expect(
    within(dialog).getByText('Licence plates will read this footage again with its current model.'),
  ).toBeInTheDocument();
  expect(within(dialog).getByText(/^All \d+ cameras it is on for$/)).toBeInTheDocument();
  expect(within(dialog).getByText(/^About \d+ hours$/)).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Start' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'Re-analyse footage' })).toBeNull();
  });
  const start = writes.find((write) => write.startsWith('POST reindex '));
  expect(start).toBeDefined();
  expect(JSON.parse(start?.slice('POST reindex '.length) ?? '{}')).toMatchObject({
    module: 'plates',
    allCameras: true,
  });
  // The run is listed with its state.
  const runs = await within(card).findByRole('table', { name: 'Re-analysis runs' });
  expect(within(runs).getByRole('cell', { name: 'All cameras' })).toBeInTheDocument();
});

test('a run shows its progress as it goes', async () => {
  await renderPage();
  const { user, card, dialog } = await openDialog();
  await user.click(within(dialog).getByRole('button', { name: 'Next' }));
  await user.click(within(dialog).getByRole('button', { name: 'Start' }));
  const runs = await within(card).findByRole('table', { name: 'Re-analysis runs' });
  // The mock moves a run on each time it is read: running, ten tracks at a time.
  await waitFor(
    () => {
      expect(within(runs).getByText(/\d+ of 40 tracks/)).toBeInTheDocument();
    },
    { timeout: 15_000 },
  );
  expect(within(runs).getByText('Running')).toBeInTheDocument();
}, 20_000);

test('a running run can be cancelled, and the hours of older versions are read again', async () => {
  let staleRead = 0;
  const { api } = await renderPage({
    read: (target) => {
      if (target === 'reindex/stale') staleRead += 1;
      return undefined;
    },
  });
  await api.startReindex({
    module: 'plates',
    allCameras: true,
    from: new Date(Date.now() - 3_600_000).toISOString(),
    to: new Date().toISOString(),
  });
  const user = userEvent.setup();
  const card = await screen.findByRole('region', { name: 'Re-analyse footage' });
  const runs = await within(card).findByRole('table', { name: 'Re-analysis runs' });
  await user.click(
    await within(runs).findByRole('button', {
      name: 'Cancel re-analysing Licence plates on All cameras',
    }),
  );
  expect(await within(runs).findByText('Cancelled')).toBeInTheDocument();
  expect(within(runs).queryByRole('button', { name: /Cancel re-analysing/ })).toBeNull();
  // Read once with the page, and again as the run ended: some of its hours were read again.
  await waitFor(() => {
    expect(staleRead).toBe(2);
  });
});

const HOUR_SPAN = () => ({
  module: 'plates',
  allCameras: true,
  from: new Date(Date.now() - 3_600_000).toISOString(),
  to: new Date().toISOString(),
});

test('a run listed twice in one answer is shown once', async () => {
  await renderPage({
    seed: async (api) => {
      for (let index = 0; index < 2; index++) {
        await api.cancelReindex((await api.startReindex(HOUR_SPAN())).id);
      }
    },
    read: (target, body) => {
      if (target !== 'reindex') return undefined;
      const page = body as ReindexJobsPage;
      return { ...page, items: [...page.items, ...page.items.slice(0, 1)] };
    },
  });
  const card = await screen.findByRole('region', { name: 'Re-analyse footage' });
  const runs = await within(card).findByRole('table', { name: 'Re-analysis runs' });
  expect(within(runs).getAllByText('Cancelled')).toHaveLength(2);
});

test('a running run that ends off the first page stays in the list with its new state', async () => {
  let long = '';
  const { api } = await renderPage({
    seed: async (box) => {
      long = (await box.startReindex(HOUR_SPAN())).id;
    },
  });
  const card = await screen.findByRole('region', { name: 'Re-analyse footage' });
  const runs = await within(card).findByRole('table', { name: 'Re-analysis runs' });
  await within(runs).findByText(/Running|Waiting/);
  // Ten newer runs end while the long one goes on, then it ends too: it is older than the first page.
  for (let index = 0; index < 10; index++) {
    await api.cancelReindex((await api.startReindex(HOUR_SPAN())).id);
  }
  await api.cancelReindex(long);
  await waitFor(
    () => {
      expect(within(runs).getAllByText('Cancelled')).toHaveLength(11);
    },
    { timeout: 15_000 },
  );
  expect(within(runs).queryByText('Running')).toBeNull();
}, 20_000);

test('the runs show the newest first, Load more adds older ones and goes at the end', async () => {
  const span = {
    module: 'plates',
    allCameras: true,
    from: new Date(Date.now() - 3_600_000).toISOString(),
    to: new Date().toISOString(),
  };
  await renderPage({
    seed: async (api) => {
      // Twelve finished runs, then one still going: the newest, on top of every page.
      for (let index = 0; index < 12; index++) {
        const run = await api.startReindex(span);
        await api.cancelReindex(run.id);
      }
      await api.startReindex(span);
    },
  });
  const user = userEvent.setup();
  const card = await screen.findByRole('region', { name: 'Re-analyse footage' });
  const runs = await within(card).findByRole('table', { name: 'Re-analysis runs' });
  const bodyRows = () => within(runs).getAllByRole('row').slice(1);
  // The first page: the run going, then the ten newest finished.
  await waitFor(() => {
    expect(bodyRows()).toHaveLength(11);
  });
  expect(bodyRows()[0]).not.toHaveTextContent('Cancelled');
  expect(within(runs).getAllByText('Cancelled')).toHaveLength(10);

  await user.click(within(card).getByRole('button', { name: 'Load more' }));

  await waitFor(() => {
    expect(within(runs).getAllByText('Cancelled')).toHaveLength(12);
  });
  expect(bodyRows()).toHaveLength(13);
  expect(within(card).queryByRole('button', { name: 'Load more' })).toBeNull();
});

test("a camera's panel has no hourly budget of its own, and plates' rows only where plates run", async () => {
  // Plates on for the gate alone.
  await renderPage({ cameras: ['gate'] });
  const user = userEvent.setup();
  /** The camera panel's Detection group, once the module list says where plates run. */
  const detection = async (name: string, plates: boolean) => {
    window.location.hash = `#/settings/cameras/${name.toLowerCase()}`;
    const panel = await screen.findByRole('complementary', { name }, { timeout: 5000 });
    await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
    const group = await within(panel).findByRole(
      'region',
      { name: 'Detection' },
      { timeout: 5000 },
    );
    // Text, not roles: the page behind is large and a role query over it is slow.
    await waitFor(() => {
      expect(group.textContent).toContain('Woken by');
      if (plates) expect(group.textContent).toContain('Minimum plate height');
    });
    return group;
  };
  expect((await detection('Gate', true)).textContent).not.toContain('Hourly budget');
  // Plates' block is only where plates run; the budget row is gone.
  const yard = await detection('Yard', false);
  expect(yard.textContent).not.toContain('Hourly budget');
  expect(yard.textContent).not.toContain('Minimum plate height');
}, 60_000);

test('a camera the module is off for is refused at the cameras, and the dialog stays', async () => {
  // Plates on for the gate alone; the run asks for it and another camera the box turns down.
  await renderPage({
    cameras: ['gate'],
    read: (target, body) =>
      target === 'modules'
        ? (body as { id: string; onCameras: string[] }[]).map((module) =>
            module.id === 'plates' ? { ...module, onCameras: ['gate', 'dune'] } : module,
          )
        : undefined,
  });
  const { user, dialog } = await openDialog();
  await user.click(within(dialog).getByRole('checkbox', { name: 'Gate' }));
  await user.click(within(dialog).getByRole('button', { name: 'Next' }));
  await user.click(within(dialog).getByRole('button', { name: 'Start' }));
  expect(await within(dialog).findByText(/Licence plates is off for Dune/)).toBeInTheDocument();
  expect(screen.getByRole('dialog', { name: 'Re-analyse footage' })).toBeInTheDocument();
});

test('a start that some cameras took before one was refused says which, and asks only for the rest', async () => {
  // Plates on for the gate and the yard; the list offers the dune too, which the box refuses.
  await renderPage({
    cameras: ['gate', 'yard'],
    read: (target, body) =>
      target === 'modules'
        ? (body as { id: string; onCameras: string[] }[]).map((module) =>
            module.id === 'plates'
              ? { ...module, onCameras: ['gate', 'dune', 'yard'] }
              : module,
          )
        : undefined,
  });
  const { user, card, dialog } = await openDialog();
  await user.click(within(dialog).getByRole('checkbox', { name: 'Yard' }));
  await user.click(within(dialog).getByRole('button', { name: 'Next' }));
  await user.click(within(dialog).getByRole('button', { name: 'Start' }));

  expect(
    await within(dialog).findByText(/^Started for Gate\. Licence plates is off for Dune\./),
  ).toBeInTheDocument();
  // The gate started: what Start asks for next is the dune alone.
  expect(within(dialog).getByRole('checkbox', { name: 'Gate' })).not.toBeChecked();
  expect(within(dialog).getByRole('checkbox', { name: 'Dune' })).toBeChecked();
  await user.click(within(dialog).getByRole('button', { name: 'Close' }));
  const runs = await within(card).findByRole('table', { name: 'Re-analysis runs' });
  expect(within(runs).getByRole('cell', { name: 'Gate' })).toBeInTheDocument();
});

test('a model installed on Intelligence reads the modules again, so Needs models goes without a reload', async () => {
  let modulesRead = 0;
  await renderPage({
    tab: 'models',
    read: (target) => {
      if (target === 'modules') modulesRead += 1;
      return undefined;
    },
  });
  const user = userEvent.setup();
  // A model's row in the library: the table row of its name.
  const rowOf = (name: string) => {
    const row = screen.getByText(name, { exact: true }).closest('tr');
    if (!row) throw new Error(`no row for ${name}`);
    return row;
  };
  for (const name of ['oim-v9t-384', 'fpo-cct-xs-v2']) {
    await screen.findByText(name, { exact: true });
    await user.click(within(rowOf(name)).getByRole('button', { name: 'Install' }));
  }
  const before = modulesRead;
  // The library is read every second while a download runs; once both are in, the modules are too.
  await waitFor(
    () => {
      for (const name of ['oim-v9t-384', 'fpo-cct-xs-v2']) {
        // A module's installed model says how it is used (2026-11-16).
        expect(within(rowOf(name)).getByText('In use')).toBeTruthy();
      }
    },
    { timeout: 15_000 },
  );
  await waitFor(() => {
    expect(modulesRead).toBeGreaterThan(before);
  });
  window.location.hash = '#/settings/modules';
  const table = await screen.findByRole('table', { name: 'Modules' });
  const row = within(table).getByRole('button', { name: 'Licence plates' }).closest('tr');
  if (!row) throw new Error('no plates row');
  await waitFor(() => {
    expect(within(row).queryByText('Needs models')).toBeNull();
  });
  expect(within(row).getByText('All')).toBeInTheDocument();
}, 25_000);

test('a module switched on before it became unavailable is not offered for re-analysis', async () => {
  // Seen on a real server: faces stored on, no face model in the catalogue; the box answers 409.
  const facesStoredOn: ModuleInfo = {
    ...FACES_MODULE,
    on: true,
    onCameras: ['gate'],
    state: 'unavailable',
  };
  const platesOn: ModuleInfo = { ...PLATES_MODULE, on: true, onCameras: ['gate'], state: 'on' };
  expect(reindexModules([platesOn, facesStoredOn]).map((module) => module.id)).toEqual(['plates']);

  const { writes } = await renderPage({
    read: (target, body) =>
      target === 'modules'
        ? (body as ModuleInfo[]).map((module) =>
            module.id === FACES_MODULE.id ? { ...module, ...facesStoredOn } : module,
          )
        : undefined,
  });
  const { user, dialog } = await openDialog();
  expect(within(dialog).queryByText(/Face recognition/)).toBeNull();
  await user.click(within(dialog).getByRole('button', { name: 'Next' }));
  expect(
    within(dialog).getByText('Licence plates will read this footage again with its current model.'),
  ).toBeInTheDocument();
  expect(writes.some((write) => write.includes('"module":"faces"'))).toBe(false);
});
