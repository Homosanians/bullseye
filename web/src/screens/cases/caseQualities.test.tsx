import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { CaseClip, Coverage, StreamRole } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { RecordedPlayer } from '../../video/recordedPlayer';
import { AddToCaseDialog } from './AddToCaseDialog';
import { toLocalInput } from './caseText';
import { CasePage } from './CasePage';
import { chooseQuality, keptOf, windowsOf } from './clipQualities';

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

/**
 * The mocked box, its coverage of every camera rewritten to the roles given. `mainFromMinute`:
 * main starts that many minutes into each coverage request (retention took the rest).
 * `clipHolds`: the stream every clip download says it holds.
 */
function box(
  kept: StreamRole[],
  { mainFromMinute, clipHolds }: { mainFromMinute?: number; clipHolds?: StreamRole } = {},
) {
  const mock = createMockControlPlane(Date.now(), {});
  const requests: string[] = [];
  const fetch: Fetch = async (input, init) => {
    requests.push(`${init?.method ?? 'GET'} ${input}`);
    if (input.includes('/coverage?')) {
      const from = Date.parse(
        new URLSearchParams(input.slice(input.indexOf('?') + 1)).get('from') ?? '',
      );
      const mainRange =
        mainFromMinute === undefined
          ? ALWAYS
          : { start: new Date(from + mainFromMinute * 60_000).toISOString(), end: ALWAYS.end };
      const coverage: Coverage = {
        streams: (['main', 'sub'] as const).map((role) => ({
          role,
          ranges: kept.includes(role) ? [role === 'main' ? mainRange : ALWAYS] : [],
        })),
        drops: [],
      };
      return new Response(JSON.stringify(coverage), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    }
    const answer = await mock.fetch(input, init);
    if (clipHolds === undefined || !input.includes('/clip?')) return answer;
    const headers = new Headers(answer.headers);
    headers.set('X-Bullseye-Stream', clipHolds);
    return new Response(await answer.blob(), { status: answer.status, headers });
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

test('the quality taken is the one asked for where it covers the span, else the one that covers more', () => {
  const coverage: Coverage = {
    streams: [
      { role: 'sub', ranges: [{ start: '2026-11-10T10:00:00Z', end: '2026-11-10T11:00:00Z' }] },
      { role: 'main', ranges: [{ start: '2026-11-10T10:30:00Z', end: '2026-11-10T11:00:00Z' }] },
    ],
    drops: [],
  };
  const at = (time: string) => Date.parse(`2026-11-10T${time}Z`);
  const choose = (asked: 'main' | 'sub', from: string, to: string) =>
    chooseQuality(asked, keptOf(coverage, at(from), at(to)));

  expect(keptOf(coverage, at('10:20:00'), at('10:40:00'))).toEqual({
    main: 600_000,
    sub: 1_200_000,
    length: 1_200_000,
  });
  expect(choose('main', '10:00:00', '10:10:00')).toEqual({ stream: 'sub', reason: 'missing' });
  expect(choose('main', '10:20:00', '10:40:00')).toEqual({ stream: 'sub', reason: 'partial' });
  expect(choose('main', '10:40:00', '10:50:00')).toEqual({ stream: 'main', reason: 'own' });
  expect(choose('sub', '10:20:00', '10:40:00')).toEqual({ stream: 'sub', reason: 'own' });
  expect(choose('main', '11:00:00', '11:10:00')).toEqual({ stream: null, reason: 'own' });
  expect(chooseQuality('main', null)).toEqual({ stream: 'main', reason: 'own' });
});

test('the clips of a case ask the coverage once per camera, over its clips’ whole stretch', () => {
  const clip = (id: string, cameraId: string, start: string, end: string) =>
    ({ id, cameraId, start, end }) as CaseClip;
  const windows = windowsOf([
    clip('a', 'shed', '2026-11-01T10:00:00.000Z', '2026-11-01T10:05:00.000Z'),
    clip('b', 'gate', '2026-11-02T10:00:00.000Z', '2026-11-02T10:05:00.000Z'),
    clip('c', 'shed', '2026-11-03T10:00:00.000Z', '2026-11-03T10:05:00.000Z'),
    // Past the 31 days one request takes: a window of its own.
    clip('d', 'shed', '2026-12-20T10:00:00.000Z', '2026-12-20T10:05:00.000Z'),
  ]);
  expect(windows.map(({ cameraId, fromMs, toMs }) => [cameraId, fromMs, toMs])).toEqual([
    ['shed', Date.parse('2026-11-01T10:00:00Z'), Date.parse('2026-11-03T10:05:00Z')],
    ['shed', Date.parse('2026-12-20T10:00:00Z'), Date.parse('2026-12-20T10:05:00Z')],
    ['gate', Date.parse('2026-11-02T10:00:00Z'), Date.parse('2026-11-02T10:05:00Z')],
  ]);
});

test('a case page asks the coverage once per camera, and not again when a note is saved', async () => {
  const user = userEvent.setup();
  const { api, requests } = box(['main', 'sub']);
  renderWith(api, <CasePage caseId="shed-break-in" />);
  await waitFor(() => {
    expect(requests.filter((request) => request.includes('/coverage?'))).toHaveLength(2);
  });
  const note = (
    await screen.findAllByRole<HTMLInputElement>('textbox', { name: /^Note for the clip/ })
  )[1] as HTMLInputElement;
  await user.type(note, 'Seen');
  await user.tab();
  await waitFor(() => {
    expect(requests).toContain('PATCH api/v1/cases/shed-break-in/clips/clip-2');
  });
  expect(requests.filter((request) => request.includes('devices/shed/coverage?'))).toHaveLength(1);
  expect(requests.filter((request) => request.includes('devices/gate/coverage?'))).toHaveLength(1);
});

test('a HQ clip whose HQ covers only part of it takes LQ and says it is kept for the whole clip', async () => {
  const { api } = box(['main', 'sub'], { mainFromMinute: 1 });
  renderWith(api, <CasePage caseId="shed-break-in" />);
  const list = await screen.findByRole('region', { name: 'Clips' });
  const explained = await within(list).findAllByRole('button', { name: 'LQ' });
  expect(explained).toHaveLength(2);
  for (const badge of explained) {
    expect(badge).toHaveAccessibleDescription('Only standard quality is kept for the whole clip.');
  }
  expect(within(list).queryByText('HQ')).toBeNull();
});

test('a download the box answers in LQ where HQ was asked says so in the result line', async () => {
  Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:clip'), revokeObjectURL: vi.fn() });
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const { api } = box(['main', 'sub'], { clipHolds: 'sub' });
  renderWith(api, <CasePage caseId="shed-break-in" />);
  const user = userEvent.setup();
  const buttons = await screen.findAllByRole('button', { name: /^Download the clip/ });

  await user.click(buttons[0] as HTMLElement);

  expect(
    await screen.findByText(
      'Downloaded in standard quality: high quality is not kept for this clip.',
    ),
  ).toBeInTheDocument();
});

test('a HQ clip whose HQ aged out shows LQ, its badge says so, and downloads the sub stream', async () => {
  Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:clip'), revokeObjectURL: vi.fn() });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const { api, requests } = box(['sub']);
  renderWith(api, <CasePage caseId="shed-break-in" />);
  const user = userEvent.setup();

  // clip-1 and clip-3 were added in HQ; only LQ is kept of them now. Their LQ badge says so, on
  // hover, focus or a tap; no line of its own repeats it under the actions.
  const list = await screen.findByRole('region', { name: 'Clips' });
  const explained = await within(list).findAllByRole('button', { name: 'LQ' });
  expect(explained).toHaveLength(2);
  for (const badge of explained) {
    expect(badge).toHaveAccessibleDescription('Only standard quality is kept for this clip.');
  }
  expect(within(list).queryByText(/quality is kept/, { selector: 'p' })).toBeNull();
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
  // An HQ clip kept in its own quality has no explanation: its badge is no button and says nothing more.
  expect(screen.queryByRole('button', { name: 'HQ' })).toBeNull();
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
  expect(within(list).queryByRole('button', { name: /^(HQ|LQ)$/ })).toBeNull();
  expect(screen.queryByText(/quality is kept for this clip/)).toBeNull();
});

test('the player of a clip with only LQ kept offers no HQ', async () => {
  vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
  const { api } = box(['sub']);
  renderWith(api, <CasePage caseId="shed-break-in" />);
  const user = userEvent.setup();
  await screen.findAllByRole('button', { name: 'LQ' });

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

test('add to case asks the coverage once as it opens, then once after the edits stop', async () => {
  const { api, requests } = box(['main', 'sub']);
  renderWith(
    api,
    <AddToCaseDialog
      cameraId="shed"
      cameraName="Shed"
      playheadMs={PLAYHEAD}
      stream="main"
      onClose={vi.fn()}
      onAdded={vi.fn()}
    />,
  );
  const asked = () => requests.filter((request) => request.includes('/coverage?')).length;
  await waitFor(() => {
    expect(asked()).toBe(1);
  });

  const end = screen.getByLabelText<HTMLInputElement>('End');
  for (const seconds of [40, 50, 60]) {
    fireEvent.change(end, { target: { value: toLocalInput(PLAYHEAD + seconds * 1000) } });
  }
  expect(asked()).toBe(1);
  await waitFor(() => {
    expect(asked()).toBe(2);
  });
  await new Promise((resolve) => setTimeout(resolve, 500));
  expect(asked()).toBe(2);
});
