import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { Coverage } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { RecordedPlayer } from '../../video/recordedPlayer';
import { AddToCaseDialog } from './AddToCaseDialog';
import { CasePage } from './CasePage';
import { keptRoles, keptStream } from './clipQualities';

/*
 * Retention by space keeps HQ (main) fewer days than LQ (sub): a case never offers a quality
 * the recorder no longer has for a span.
 */

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

const PLAYHEAD = Date.parse('2026-10-22T14:03:10.000Z');
/** The start of a clip added around the playhead: 30 s before it. */
const ADDED_FROM = new Date(PLAYHEAD - 30_000).toISOString();

const ALWAYS = { start: '2000-01-01T00:00:00.000Z', end: '2100-01-01T00:00:00.000Z' };

/** The mocked box, its coverage of every camera rewritten to the roles given. */
function box(kept: ('main' | 'sub')[]) {
  const mock = createMockControlPlane(Date.now(), {});
  const requests: string[] = [];
  const fetch: Fetch = async (input, init) => {
    requests.push(`${init?.method ?? 'GET'} ${input}`);
    if (input.includes('/coverage?')) {
      const coverage: Coverage = {
        streams: (['main', 'sub'] as const).map((role) => ({
          role,
          ranges: kept.includes(role) ? [ALWAYS] : [],
        })),
        drops: [],
      };
      return new Response(JSON.stringify(coverage), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    }
    return mock.fetch(input, init);
  };
  return { api: createApiClient({ fetch }), requests };
}

function renderWith(api: ReturnType<typeof createApiClient>, ui: React.ReactNode) {
  return render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>{ui}</AsAdmin>
    </ApiContext>,
  );
}

test('the kept roles are those with footage in the span, and the one asked for wins where it is kept', () => {
  const coverage: Coverage = {
    streams: [
      { role: 'sub', ranges: [{ start: '2026-11-10T10:00:00Z', end: '2026-11-10T11:00:00Z' }] },
      { role: 'main', ranges: [{ start: '2026-11-10T10:30:00Z', end: '2026-11-10T11:00:00Z' }] },
    ],
    drops: [],
  };
  const at = (time: string) => Date.parse(`2026-11-10T${time}Z`);
  expect(keptRoles(coverage, at('10:00:00'), at('10:10:00'))).toEqual(['sub']);
  expect(keptRoles(coverage, at('10:20:00'), at('10:40:00'))).toEqual(['main', 'sub']);
  expect(keptRoles(coverage, at('11:00:00'), at('11:10:00'))).toEqual([]);

  expect(keptStream('main', ['sub'])).toBe('sub');
  expect(keptStream('sub', ['main'])).toBe('main');
  expect(keptStream('main', ['main', 'sub'])).toBe('main');
  expect(keptStream('main', [])).toBe('main');
  expect(keptStream('main', null)).toBe('main');
});

test('a HQ clip whose HQ aged out shows LQ, says so, and downloads the sub stream', async () => {
  Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:clip'), revokeObjectURL: vi.fn() });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const { api, requests } = box(['sub']);
  renderWith(api, <CasePage caseId="shed-break-in" />);
  const user = userEvent.setup();

  // clip-1 and clip-3 were added in HQ; only LQ is kept of them now.
  expect(await screen.findAllByText('Only standard quality is kept for this clip.')).toHaveLength(
    2,
  );
  const list = screen.getByRole('region', { name: 'Clips' });
  expect(within(list).queryByText('HQ')).toBeNull();
  expect(within(list).getAllByText('LQ')).toHaveLength(3);

  const buttons = screen.getAllByRole('button', { name: /^Download the clip/ });
  await user.click(buttons[0] as HTMLElement);
  await waitFor(() => {
    expect(click).toHaveBeenCalled();
  });
  expect(requests.find((request) => request.includes('/clip?'))).toMatch(/&stream=sub$/);
});

test('a clip whose HQ is kept stays HQ and says nothing', async () => {
  const { api } = box(['main', 'sub']);
  renderWith(api, <CasePage caseId="shed-break-in" />);
  await screen.findAllByRole('button', { name: /^Play the clip/ });
  await waitFor(() => {
    expect(screen.getAllByText('HQ')).toHaveLength(2);
  });
  expect(screen.queryByText(/quality is kept for this clip/)).toBeNull();
});

test('a clip whose span kept no footage at all claims no quality', async () => {
  const { api } = box([]);
  renderWith(api, <CasePage caseId="shed-break-in" />);
  await screen.findAllByRole('button', { name: /^Play the clip/ });
  const list = screen.getByRole('region', { name: 'Clips' });
  await waitFor(() => {
    expect(within(list).queryByText('LQ')).toBeNull();
  });
  expect(within(list).queryByText('HQ')).toBeNull();
  expect(screen.queryByText(/quality is kept for this clip/)).toBeNull();
});

test('the player of a clip with only LQ kept offers no HQ', async () => {
  vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
  const { api } = box(['sub']);
  renderWith(api, <CasePage caseId="shed-break-in" />);
  const user = userEvent.setup();
  await screen.findAllByText('Only standard quality is kept for this clip.');

  const plays = await screen.findAllByRole('button', { name: /^Play the clip from Shed/ });
  await user.click(plays[0] as HTMLElement);
  const dialog = await screen.findByRole('dialog');
  await within(dialog).findByRole('slider', { name: 'Position in the clip' });
  expect(within(dialog).queryByRole('button', { name: /^Picture quality/ })).toBeNull();
});

test('add to case from HQ over a span with no HQ says so and adds the sub stream', async () => {
  const user = userEvent.setup();
  const { api, requests } = box(['sub']);
  const onAdded = vi.fn();
  renderWith(
    api,
    <AddToCaseDialog
      cameraId="shed"
      cameraName="Shed"
      playheadMs={PLAYHEAD}
      stream="main"
      onClose={vi.fn()}
      onAdded={onAdded}
    />,
  );

  expect(await screen.findByText(/Only standard quality is kept for this span\./)).toBeVisible();
  expect(screen.getByText(/Shed, LQ\./)).toBeInTheDocument();
  await waitFor(() => {
    expect(screen.getByRole('combobox', { name: 'Case' })).toBeEnabled();
  });
  await user.click(screen.getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(onAdded).toHaveBeenCalledTimes(1);
  });
  const added = onAdded.mock.calls[0]?.[0] as { caseId: string };
  const made = await api.getCase(added.caseId);
  expect(made.clips.find((clip) => clip.start === ADDED_FROM)).toMatchObject({
    cameraId: 'shed',
    stream: 'sub',
  });
  expect(requests.some((request) => request.includes('devices/shed/coverage?'))).toBe(true);
});

test('add to case from HQ over a span that kept HQ adds HQ and says nothing more', async () => {
  const user = userEvent.setup();
  const { api } = box(['main', 'sub']);
  const onAdded = vi.fn();
  renderWith(
    api,
    <AddToCaseDialog
      cameraId="shed"
      cameraName="Shed"
      playheadMs={PLAYHEAD}
      stream="main"
      onClose={vi.fn()}
      onAdded={onAdded}
    />,
  );
  await waitFor(() => {
    expect(screen.getByRole('combobox', { name: 'Case' })).toBeEnabled();
  });
  expect(screen.getByText(/Shed, HQ\./)).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(onAdded).toHaveBeenCalledTimes(1);
  });
  const added = onAdded.mock.calls[0]?.[0] as { caseId: string };
  expect(
    (await api.getCase(added.caseId)).clips.find((clip) => clip.start === ADDED_FROM),
  ).toMatchObject({ stream: 'main' });
  expect(screen.queryByText(/quality is kept for this span/)).toBeNull();
});
