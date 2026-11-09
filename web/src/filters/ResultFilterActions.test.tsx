import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { EventExplain, ExplainNotice, FilterSubscription, SavedFilter } from '../api/types';
import { ResultFilterActions } from './ResultFilterActions';

afterEach(() => {
  cleanup();
});

const filter: SavedFilter = {
  id: 'f-drive',
  name: 'Dune',
  visibility: 'public',
  builtIn: null,
  ownerUserId: null,
  createdBy: null,
  conditions: {
    version: 1,
    all: [
      { kind: 'camera', include: ['drive'], leaveOut: [] },
      { kind: 'label', include: ['person', 'vehicle', 'animal'], leaveOut: [] },
      { kind: 'zone', include: [{ id: 'z1' }], leaveOut: [] },
      { kind: 'moving', zones: [] },
      { kind: 'kind', include: ['car'], leaveOut: [] },
    ],
  },
  revision: 2,
  hiddenCameras: 0,
  created: '2026-11-01T08:00:00Z',
  updated: '2026-11-01T08:00:00Z',
};

const notice = (over: Partial<ExplainNotice>): ExplainNotice => ({
  at: '2026-11-06T19:00:00Z',
  mine: true,
  userName: 'admin',
  filterId: 'f-drive',
  filterName: 'Dune',
  filterRevision: 2,
  channel: 'push',
  level: 'important',
  result: 'sent',
  delivery: 'sent',
  ...over,
});

const explain = (notices: ExplainNotice[]): EventExplain => ({
  eventId: 'e1',
  filter,
  revision: 2,
  asItIsNow: false,
  conditions: [
    { index: 0, kind: 'camera', state: 'matched' },
    { index: 1, kind: 'label', state: 'matched', score: 0.89 },
    { index: 2, kind: 'zone', state: 'matched', zonesEntered: ['Dune'] },
    { index: 3, kind: 'moving', state: 'counted_at_the_time' },
    { index: 4, kind: 'kind', state: 'not_matched' },
  ],
  notices,
  urgency: 'normal',
  keepsFootage: true,
});

const subscription: FilterSubscription = {
  id: 's1',
  userId: 'u1',
  filterId: 'f-drive',
  channels: ['push'],
  level: 'important',
  breakSeconds: null,
  quietHours: null,
  setBy: 'self',
  setByUserId: null,
  policy: 'may_leave',
  pausedUntil: null,
  mayLeave: true,
  followsLevel: false,
  nudge: 0,
  urgency: 'normal',
};

/** The box answers when told: the panel is open and waiting until then. */
function renderActions(answer: EventExplain) {
  let answerNow: () => void = () => undefined;
  const asked = new Promise<EventExplain>((resolve) => {
    answerNow = () => {
      resolve(answer);
    };
  });
  const put = vi.fn((_id: string, draft: { pausedUntil?: string | null }) =>
    Promise.resolve({ ...subscription, pausedUntil: draft.pausedUntil ?? null }),
  );
  const api = {
    explainEvent: () => asked,
    getMyFilterSubscription: () => Promise.resolve(subscription),
    putMyFilterSubscription: put,
  } as unknown as ApiClient;
  render(
    <ApiContext value={api}>
      <ResultFilterActions
        eventId="e1"
        filter={filter}
        cameraName={(id) => (id === 'drive' ? 'Dune' : id)}
      />
    </ApiContext>,
  );
  return {
    user: userEvent.setup(),
    put,
    answer: async () => {
      await act(async () => {
        answerNow();
        await asked;
      });
    },
  };
}

const why = () => screen.getByRole('button', { name: 'Why is this here?' });
const rowsOf = (name: string) =>
  within(screen.getByRole('list', { name })).getAllByRole('listitem');
/** A row as a screen reader meets it: its icon's name, then its words. */
const said = (row: HTMLElement) =>
  `${within(row).getByRole('img').getAttribute('aria-label') ?? ''}: ${row.textContent}`;

test('closed, the pane shows the link alone: no rows, no pause', () => {
  renderActions(explain([]));
  expect(why()).toHaveAttribute('aria-expanded', 'false');
  expect(screen.queryByRole('list')).toBeNull();
  expect(screen.queryByRole('button', { name: /^Pause notifications/ })).toBeNull();
});

test('while the answer comes the chevron turns busy only past the delay, never a line of text', async () => {
  const { user, answer } = renderActions(explain([notice({})]));
  await user.click(why());
  expect(why()).not.toHaveAttribute('aria-busy');
  expect(why().querySelector('[data-spinner]')).toBeNull();
  // --motion-busy-delay runs out (its CSS animation ends): the spinner takes the chevron's place.
  // jsdom has no AnimationEvent, so React listens for the prefixed name there.
  act(() => {
    fireEvent(why(), new Event('webkitAnimationEnd', { bubbles: true }));
  });
  expect(why()).toHaveAttribute('aria-busy', 'true');
  expect(why().querySelector('[data-spinner]')).not.toBeNull();
  expect(screen.queryByText(/Working it out|Loading/)).toBeNull();
  await answer();
  expect(why()).not.toHaveAttribute('aria-busy');
  expect(why().querySelector('[data-spinner]')).toBeNull();
});

test('opened, a tick, a cross or a clock per condition, its name and what the event had', async () => {
  const { user, answer } = renderActions(explain([notice({})]));
  await user.click(why());
  await answer();
  expect(screen.getByText('Matches Dune')).toBeInTheDocument();
  expect(rowsOf('Conditions').map(said)).toEqual([
    'Matched: CameraDune',
    'Matched: Person, vehicle or animal89%',
    'Matched: In its zoneDune',
    'Counted at the time: MovingCounted at the time',
    'Not matched: Car',
  ]);
  expect(rowsOf('What happened').map(said)).toEqual([
    'Notice: Push to youSent',
    'Footage: FootageKept as event footage',
  ]);
  for (const row of [...rowsOf('Conditions'), ...rowsOf('What happened')])
    expect(row.textContent).not.toMatch(/·/);
});

test("an admin sees other users' notices by name, each in plain words, a bell off for one that did not go", async () => {
  const { user, answer } = renderActions(
    explain([
      notice({}),
      notice({ mine: false, userName: 'vic', result: 'skipped' }),
      notice({ mine: false, userName: 'ann', channel: 'email', result: 'failed' }),
      notice({ mine: false, userName: 'bo', result: 'pending' }),
    ]),
  );
  await user.click(why());
  await answer();
  expect(rowsOf('What happened').map(said)).toEqual([
    'Notice: Push to youSent',
    'No notice: Push to vicNot sent: held back',
    'No notice: E-mail to annNot sent: it did not get through and will not be tried again',
    'No notice: Push to boNot sent yet: it did not get through, it will be tried again',
    'Footage: FootageKept as event footage',
  ]);
  expect(screen.queryByText(/skipped|failed|pending/)).toBeNull();
});

test('Pause notifications for 1 h is the panel’s last line, and pauses my subscription', async () => {
  const { user, answer, put } = renderActions(explain([notice({})]));
  await user.click(why());
  await answer();
  const pause = screen.getByRole('button', { name: 'Pause notifications for 1 h' });
  const body = pause.parentElement;
  expect(body?.lastElementChild).toBe(pause);
  await user.click(pause);
  expect(put).toHaveBeenCalledTimes(1);
  expect(await screen.findByText(/^Notifications paused until \d\d:\d\d$/)).toBeInTheDocument();
});
