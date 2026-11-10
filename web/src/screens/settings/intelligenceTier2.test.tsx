import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { ModelLibrary, Tier2Backlog } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { formatClock } from '../../time/boxTime';
import { Settings } from '../Settings';

/*
 * Settings › Intelligence, the tier-2 part (1f Task 19): the modules, the analysis budget and the
 * backlog, and re-analysing footage.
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
 * answer by its route, and every write is kept.
 */
async function renderPage({
  cameras,
  read,
}: {
  cameras?: readonly string[];
  read?: (target: string, body: unknown) => unknown;
} = {}) {
  const box = createMockControlPlane(Date.now());
  const api = createApiClient({ fetch: box.fetch });
  if (cameras === undefined) {
    await api.updateSettings({ values: { 'analysis.plates': true } });
  } else {
    for (const camera of cameras) {
      await api.updateCameraSettings(camera, { values: { 'analysis.plates': true } });
    }
  }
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
  window.location.hash = '#/settings/intelligence';
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return { writes, api };
}

const modulesTable = () => screen.findByRole('table', { name: 'Modules' });

async function moduleRow(name: string) {
  const cell = await within(await modulesTable()).findByRole('cell', { name });
  const row = cell.closest('tr');
  if (!row) throw new Error(`no row for ${name}`);
  return row;
}

// ---------- The plan's tests (1f Task 19) ----------

test('a spent cap shows the held count and when work resumes', async () => {
  const resumes = new Date(Date.now() + 40 * 60_000).toISOString();
  // The first camera's two waiting jobs are held; the others' are not.
  await renderPage({
    read: (target, body) =>
      target === 'tier2/backlog'
        ? ({
            ...(body as Tier2Backlog),
            rows: (body as Tier2Backlog).rows.map((row, index) => ({
              ...row,
              held: { detection: index === 0 ? 2 : 0 },
            })),
            hour: { usedSeconds: 640, capSeconds: 600, resumesAt: resumes },
          } satisfies Tier2Backlog)
        : undefined,
  });
  const budget = await screen.findByRole('region', { name: 'Analysis budget' });
  expect(
    await within(budget).findByText(
      `2 jobs wait for the budget. Work resumes at ${formatClock(resumes)}.`,
    ),
  ).toBeInTheDocument();
  // The meter names what went over the budget: alerts are never held, so use may pass the cap.
  expect(
    within(budget).getByRole('button', {
      name: 'Analysis in the last hour: Used 10 min, Over the budget 40 s, Budget 10 min',
    }),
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

test('plates show needs models until both are present', async () => {
  const withInstalled =
    (...names: string[]) =>
    (target: string, body: unknown) =>
      target === 'intelligence/models'
        ? ({
            ...(body as ModelLibrary),
            models: (body as ModelLibrary).models.map((model) =>
              names.includes(model.name) ? { ...model, state: 'installed' as const } : model,
            ),
          } satisfies ModelLibrary)
        : undefined;

  await renderPage({ read: withInstalled() });
  let row = await moduleRow('Licence plates');
  expect(await within(row).findByText('Needs models')).toBeInTheDocument();
  // "Download" takes the reader to the module's models in the library.
  expect(
    within(row).getByRole('button', { name: 'Download the models of Licence plates' }),
  ).toBeInTheDocument();
  document.body.innerHTML = '';

  await renderPage({ read: withInstalled('oim-v9t-384') });
  row = await moduleRow('Licence plates');
  expect(await within(row).findByText('Needs models')).toBeInTheDocument();
  document.body.innerHTML = '';

  await renderPage({ read: withInstalled('oim-v9t-384', 'fpo-cct-xs-v1') });
  row = await moduleRow('Licence plates');
  expect(await within(row).findByText('On')).toBeInTheDocument();
  expect(within(row).queryByText('Needs models')).toBeNull();
});

// ---------- Re-analyse footage ----------

async function openDialog() {
  const user = userEvent.setup();
  const card = await screen.findByRole('region', { name: 'Re-analyse footage' });
  await user.click(within(card).getByRole('button', { name: 'Re-analyse footage' }));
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
    within(dialog).getByText(/Licence plates reads the footage of all \d+ cameras/),
  ).toBeInTheDocument();
  expect(within(dialog).getByText(/That is about \d+ hours of footage/)).toBeInTheDocument();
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

test('a running run can be cancelled', async () => {
  const { api } = await renderPage();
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
});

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
