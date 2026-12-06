import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type {
  BoxEventModel,
  Device,
  EventKind,
  EventListResponse,
  EventQuery,
  HealthProblem,
  ModuleInfo,
} from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { HEALTH_PROBLEMS_POLL_MS, HealthProblems } from './HealthProblems';

const NOW = Date.parse('2026-11-22T12:00:00Z');
const MINUTE = 60_000;

function event(id: string, overrides: Partial<BoxEventModel> = {}): BoxEventModel {
  return {
    id,
    source: 'system',
    kind: 'recording_degraded',
    cameraId: 'yard',
    severity: 'warning',
    start: new Date(NOW - 40 * MINUTE).toISOString(),
    end: null,
    message: 'Yard is recording in low quality only.',
    ...overrides,
  };
}

function problem(e: BoxEventModel, count = 1, lostSeconds = 0): HealthProblem {
  // As the server sends it: a camera health problem's event carries its count and lost seconds too.
  return { event: { ...e, count, lostSeconds }, dismissed: false, count, lostSeconds };
}

interface Fake {
  client: ApiClient;
  problems: HealthProblem[];
  history: BoxEventModel[];
  listEventsPage: ReturnType<typeof vi.fn<(query: EventQuery) => Promise<EventListResponse>>>;
  dismissProblem: ReturnType<typeof vi.fn<(id: string) => Promise<void>>>;
  getHealthProblems: ReturnType<typeof vi.fn<() => Promise<HealthProblem[]>>>;
}

function fake(problems: HealthProblem[], history: BoxEventModel[] = []): Fake {
  const state = { problems, history } as Fake;
  // As the server pages: newest first, past `before`, at most `limit` rows.
  state.listEventsPage = vi.fn((query: EventQuery) => {
    const kept = state.history.filter(
      (row) =>
        (query.severity === undefined || query.severity.includes(row.severity)) &&
        (query.kind === undefined || row.kind === query.kind) &&
        !(query.notKind ?? []).includes(row.kind),
    );
    const after =
      query.before === undefined ? 0 : kept.findIndex((row) => row.id === query.before) + 1;
    return Promise.resolve({ items: kept.slice(after, after + (query.limit ?? kept.length)) });
  });
  state.dismissProblem = vi.fn(() => Promise.resolve());
  state.getHealthProblems = vi.fn(() => Promise.resolve(state.problems));
  state.client = {
    getHealthProblems: state.getHealthProblems,
    dismissProblem: state.dismissProblem,
    listEventsPage: state.listEventsPage,
    eventsSocketUrl: () => 'ws://server.example/events/stream',
    listDevices: () =>
      Promise.resolve([
        { id: 'yard', name: 'Yard' },
        { id: 'gate', name: 'Gate' },
      ] as Device[]),
    listModules: () =>
      Promise.resolve([
        { id: 'plates', name: 'Licence plates' },
        { id: 'faces', name: 'Face recognition' },
      ] as ModuleInfo[]),
    listEventKinds: () =>
      Promise.resolve([
        { source: 'system', kind: 'camera_offline', class: 'status' },
        { source: 'system', kind: 'recording_degraded', class: 'status' },
        { source: 'onvif_profile_t', kind: 'motion', class: 'alarm' },
      ] as EventKind[]),
  } as unknown as ApiClient;
  return state;
}

let sockets = fakeSockets();

function renderWith(state: Fake) {
  sockets = fakeSockets();
  return render(
    <ApiContext value={state.client}>
      <LiveSocketContext value={sockets.create}>
        <HealthProblems />
      </LiveSocketContext>
    </ApiContext>,
  );
}

const clicker = () => userEvent.setup({ pointerEventsCheck: 0 });

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

function activeList(): HTMLElement {
  return screen.getByRole('list', { name: 'Active problems' });
}

test('showsActiveWithDuration', async () => {
  renderWith(fake([problem(event('w1'), 3, 720)]));

  const row = (
    await within(await screen.findByRole('list', { name: 'Active problems' })).findByText(
      'Yard is recording in low quality only.',
    )
  ).closest('li') as HTMLElement;
  expect(within(row).getByText('Yard')).toBeInTheDocument();
  expect(within(row).getByText('For 40 min, 3 drops, 12 min lost')).toBeInTheDocument();
});

test('anAiModulesProblemIsNamedByItsModuleNotServer', async () => {
  const stuck = (id: string, moduleId: string, name: string) =>
    problem(
      event(id, {
        kind: 'ai_module_stuck',
        cameraId: null,
        severity: 'error',
        moduleId,
        message: `${name} has a job that does not return, so it takes no more work.`,
      }),
    );
  renderWith(
    fake([stuck('a1', 'plates', 'Licence plates'), stuck('a2', 'faces', 'Face recognition')]),
  );

  const list = await screen.findByRole('list', { name: 'Active problems' });
  for (const name of ['Licence plates', 'Face recognition']) {
    const row = (await within(list).findByText(new RegExp(`^${name} has a job`))).closest(
      'li',
    ) as HTMLElement;
    expect(await within(row).findByText(name)).toBeInTheDocument();
  }
  expect(within(list).queryByText('Server')).toBeNull();
});

test('errorHasNoDismiss', async () => {
  renderWith(
    fake([
      problem(
        event('e1', {
          kind: 'camera_offline',
          severity: 'error',
          message: 'Gate is offline.',
          cameraId: 'gate',
        }),
      ),
      problem(event('w1')),
    ]),
  );

  await within(await screen.findByRole('list', { name: 'Active problems' })).findByText(
    'Gate is offline.',
  );
  const error = within(activeList()).getByText('Gate is offline.').closest('li') as HTMLElement;
  const warning = within(activeList())
    .getByText('Yard is recording in low quality only.')
    .closest('li') as HTMLElement;
  expect(within(error).queryByRole('button', { name: /Dismiss/ })).toBeNull();
  expect(within(warning).getByRole('button', { name: /Dismiss/ })).toBeInTheDocument();
});

test('dismissHidesRowAndSpinsButton', async () => {
  const state = fake([problem(event('w1'))]);
  let finish: () => void = () => undefined;
  state.dismissProblem.mockImplementation(
    () =>
      new Promise<void>((resolve) => {
        finish = resolve;
      }),
  );
  renderWith(state);
  const button = await within(
    await screen.findByRole('list', { name: 'Active problems' }),
  ).findByRole('button', {
    name: /Dismiss/,
  });

  await clicker().click(button);

  expect(state.dismissProblem).toHaveBeenCalledWith('w1');
  expect(button).toHaveAttribute('aria-busy', 'true');
  state.problems = [{ ...problem(event('w1')), dismissed: true }];
  await act(async () => {
    finish();
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(screen.queryByRole('list', { name: 'Active problems' })).toBeNull();
  });
  expect(screen.getByText('Nothing is wrong now')).toBeInTheDocument();
});

test('historyFiltersBySeverity', async () => {
  const state = fake([], [event('h1', { end: new Date(NOW - 10 * MINUTE).toISOString() })]);
  renderWith(state);
  await waitFor(() => {
    expect(state.listEventsPage).toHaveBeenCalled();
  });

  await clicker().click(screen.getByRole('radio', { name: 'Errors' }));

  await waitFor(() => {
    expect(state.listEventsPage).toHaveBeenLastCalledWith(
      expect.objectContaining({ source: 'system', severity: ['error'] }),
    );
  });
});

test('historyLeavesOutACorrectedCameraClockByDefault', async () => {
  // Bullseye corrects the clock itself; the entry is for the camera's log.
  const state = fake(
    [],
    [
      event('c1', {
        kind: 'camera_clock_rate_corrected',
        cameraId: 'gate',
        severity: 'info',
        start: new Date(NOW - 53 * MINUTE).toISOString(),
        end: new Date(NOW - 53 * MINUTE).toISOString(),
        message:
          'Gate, main stream: its clock runs at 1.01× real time; Bullseye corrects the timestamps.',
      }),
      event('h1', { end: new Date(NOW - 10 * MINUTE).toISOString() }),
    ],
  );
  renderWith(state);

  const table = await screen.findByRole('table', { name: 'History' });
  expect(
    await within(table).findByTitle('Yard is recording in low quality only.'),
  ).toBeInTheDocument();
  expect(within(table).queryByTitle(/its clock runs at/)).not.toBeInTheDocument();
  expect(state.listEventsPage).toHaveBeenLastCalledWith(
    expect.objectContaining({ source: 'system', notKind: ['camera_clock_rate_corrected'] }),
  );
});

test('historyRowShowsCountAndLost', async () => {
  renderWith(
    fake(
      [],
      [
        event('h1', {
          end: new Date(NOW - 10 * MINUTE).toISOString(),
          count: 3,
          lostSeconds: 720,
        }),
      ],
    ),
  );

  const table = await screen.findByRole('table', { name: 'History' });
  expect(await within(table).findByText('3 drops, 12 min lost')).toBeInTheDocument();
  expect(within(table).getByText('30 min')).toBeInTheDocument();
});

test('noMiddleDot', async () => {
  const { container } = renderWith(
    fake(
      [problem(event('w1'), 3, 720)],
      [event('h1', { end: new Date(NOW - 10 * MINUTE).toISOString(), count: 2, lostSeconds: 90 })],
    ),
  );
  await screen.findByRole('table', { name: 'History' });
  await within(activeList()).findByText('Yard is recording in low quality only.');

  expect(container.textContent).not.toContain('·');
});

/** A promise the test settles when it chooses. */
function deferred<Value>() {
  let resolve: (value: Value) => void = () => undefined;
  const promise = new Promise<Value>((settle) => {
    resolve = settle;
  });
  return { promise, resolve };
}

test('aLateLoadMoreNeverReplacesANewerChoice', async () => {
  const ended = new Date(NOW - 10 * MINUTE).toISOString();
  const warnings = Array.from({ length: 12 }, (_, i) =>
    event(`w${String(100 + i)}`, {
      end: ended,
      start: new Date(NOW - (60 + i) * MINUTE).toISOString(),
    }),
  );
  const errors = [event('e1', { severity: 'error', kind: 'camera_offline', end: ended })];
  const state = fake([], [...warnings, ...errors]);
  const late = deferred<EventListResponse>();
  state.listEventsPage.mockImplementation((query: EventQuery) => {
    if (query.before !== undefined) return late.promise;
    const kept = state.history.filter(
      (row) => query.severity === undefined || query.severity.includes(row.severity),
    );
    return Promise.resolve({ items: kept.slice(0, query.limit) });
  });
  renderWith(state);
  const user = clicker();
  await user.click(await screen.findByRole('button', { name: 'Load more' }));

  await user.click(screen.getByRole('radio', { name: 'Errors' }));
  const table = await screen.findByRole('table', { name: 'History' });
  expect(await within(table).findByText('Yard, Camera offline')).toBeInTheDocument();
  await act(async () => {
    late.resolve({ items: [event('w999', { end: ended })] });
    await Promise.resolve();
  });

  // The errors' page stays: no skeleton, and none of the warnings' second page.
  expect(screen.getByRole('table', { name: 'History' })).toBeInTheDocument();
  expect(screen.queryByText('Yard, Low quality only')).toBeNull();
});

test('aPollSentBeforeADismissNeverBringsTheRowBack', async () => {
  vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'] });
  vi.setSystemTime(NOW);
  const state = fake([problem(event('w1'))]);
  renderWith(state);
  const button = await within(
    await screen.findByRole('list', { name: 'Active problems' }),
  ).findByRole('button', { name: /Dismiss/ });

  // A poll goes out and its answer, read before the dismiss, comes back last.
  const stale = deferred<HealthProblem[]>();
  state.getHealthProblems.mockImplementationOnce(() => stale.promise);
  act(() => {
    vi.advanceTimersByTime(HEALTH_PROBLEMS_POLL_MS);
  });
  state.problems = [{ ...problem(event('w1')), dismissed: true }];
  await act(async () => {
    button.click();
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(screen.getByText('Nothing is wrong now')).toBeInTheDocument();
  });
  await act(async () => {
    stale.resolve([problem(event('w1'))]);
    await Promise.resolve();
  });

  expect(screen.getByText('Nothing is wrong now')).toBeInTheDocument();
});

test('aDismissThatIsNotSentLeavesTheRowAndRaisesNothing', async () => {
  const state = fake([problem(event('w1'))]);
  state.dismissProblem.mockImplementation(() => Promise.reject(new TypeError('Failed to fetch')));
  renderWith(state);
  const button = await within(
    await screen.findByRole('list', { name: 'Active problems' }),
  ).findByRole('button', { name: /Dismiss/ });

  await clicker().click(button);

  await waitFor(() => {
    expect(button).not.toHaveAttribute('aria-busy', 'true');
  });
  expect(
    within(activeList()).getByText('Yard is recording in low quality only.'),
  ).toBeInTheDocument();
});

/** Ended warnings, newest first. */
function warnings(count: number): BoxEventModel[] {
  const ended = new Date(NOW - 10 * MINUTE).toISOString();
  return Array.from({ length: count }, (_, i) =>
    event(`w${String(100 + i)}`, {
      end: ended,
      start: new Date(NOW - (60 + i) * MINUTE).toISOString(),
    }),
  );
}

async function historyRows(): Promise<number> {
  const table = await screen.findByRole('table', { name: 'History' });
  // Less the header row.
  return within(table).getAllByRole('row').length - 1;
}

test('historyShowsFiveThenLoadMore', async () => {
  renderWith(fake([], warnings(12)));

  expect(await historyRows()).toBe(5);
  expect(screen.getByRole('button', { name: 'Load more' })).toBeInTheDocument();
});

test('loadMoreShowsTheNextFiveThenGoes', async () => {
  renderWith(fake([], warnings(12)));
  const user = clicker();

  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  await waitFor(async () => {
    expect(await historyRows()).toBe(10);
  });
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  await waitFor(async () => {
    expect(await historyRows()).toBe(12);
  });
  expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
});

test('healthAndHistorySayTheirCountsAfterTheirTitles', async () => {
  renderWith(fake([problem(event('w1')), problem(event('w2'))], warnings(3)));

  expect(await screen.findByRole('heading', { name: 'Health 2' })).toBeInTheDocument();
  expect(await screen.findByRole('heading', { name: 'History 3' })).toBeInTheDocument();
});

test('healthWithNoProblemsIsItsTitleAloneNotHealthZero', async () => {
  renderWith(fake([], warnings(3)));

  await screen.findByRole('heading', { name: 'History 3' });
  expect(screen.getByRole('heading', { name: 'Health' })).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Health 0' })).toBeNull();
});

test('historyCountsWhatItShowsAndAPlusWhileMoreIsLeft', async () => {
  renderWith(fake([], warnings(12)));

  expect(await screen.findByRole('heading', { name: 'History 5+' })).toBeInTheDocument();
});

test.each([5, 3])('noLoadMoreForOnly%iRows', async (count) => {
  renderWith(fake([], warnings(count)));

  expect(await historyRows()).toBe(count);
  expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
});

test('aFilterChangeGoesBackToFiveRows', async () => {
  renderWith(fake([], warnings(12)));
  const user = clicker();
  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  await waitFor(async () => {
    expect(await historyRows()).toBe(10);
  });

  await user.click(screen.getByRole('radio', { name: 'Warnings' }));

  await waitFor(async () => {
    expect(await historyRows()).toBe(5);
  });
  expect(screen.getByRole('button', { name: 'Load more' })).toBeInTheDocument();
});

test('aRangeChangeGoesBackToFiveRows', async () => {
  renderWith(fake([], warnings(12)));
  const user = clicker();
  await user.click(await screen.findByRole('button', { name: 'Load more' }));
  await waitFor(async () => {
    expect(await historyRows()).toBe(10);
  });

  await user.click(screen.getByRole('radio', { name: '7 d' }));

  await waitFor(async () => {
    expect(await historyRows()).toBe(5);
  });
});

// Every event view hears the events socket: a problem that starts while the
// page is open is in the history without a remount, and what came while the socket was down is
// read again when it comes back.
test('historyHearsANewProblemWithoutARemount', async () => {
  const state = fake([], [event('h1', { end: new Date(NOW - 10 * MINUTE).toISOString() })]);
  renderWith(state);
  expect(await historyRows()).toBe(1);

  const arrived = event('h2', { kind: 'camera_offline', start: new Date(NOW).toISOString() });
  state.history = [arrived, ...state.history];
  act(() => {
    for (const socket of sockets.opened) {
      socket.open();
      socket.text({ type: 'event', event: arrived });
    }
  });

  await waitFor(async () => {
    expect(await historyRows()).toBe(2);
  });
});

test('historyReadsAgainWhenTheEventsSocketComesBack', async () => {
  const state = fake([], [event('h1', { end: new Date(NOW - 10 * MINUTE).toISOString() })]);
  renderWith(state);
  expect(await historyRows()).toBe(1);
  expect(sockets.opened.length).toBeGreaterThan(0);
  act(() => {
    for (const socket of sockets.opened) socket.open();
  });

  state.history = [event('h2', { start: new Date(NOW).toISOString() }), ...state.history];
  const before = sockets.opened.length;
  act(() => {
    for (const socket of sockets.opened) if (!socket.closed) socket.serverCloses(1006);
  });
  await waitFor(
    () => {
      expect(sockets.opened.length).toBeGreaterThan(before);
    },
    { timeout: 3000 },
  );
  act(() => {
    for (const socket of sockets.opened.slice(before)) socket.open();
  });

  await waitFor(async () => {
    expect(await historyRows()).toBe(2);
  });
});
