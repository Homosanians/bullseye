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
} from '../../api/types';
import { HealthProblems } from './HealthProblems';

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
}

function fake(problems: HealthProblem[], history: BoxEventModel[] = []): Fake {
  const state = { problems, history } as Fake;
  state.listEventsPage = vi.fn((query: EventQuery) => {
    const kept = state.history.filter(
      (row) => query.severity === undefined || query.severity.includes(row.severity),
    );
    return Promise.resolve({ items: kept });
  });
  state.dismissProblem = vi.fn(() => Promise.resolve());
  state.client = {
    getHealthProblems: () => Promise.resolve(state.problems),
    dismissProblem: state.dismissProblem,
    listEventsPage: state.listEventsPage,
    listDevices: () =>
      Promise.resolve([
        { id: 'yard', name: 'Yard' },
        { id: 'gate', name: 'Gate' },
      ] as Device[]),
    listEventKinds: () =>
      Promise.resolve([
        { source: 'system', kind: 'camera_offline', class: 'status' },
        { source: 'system', kind: 'recording_degraded', class: 'status' },
        { source: 'onvif_profile_t', kind: 'motion', class: 'alarm' },
      ] as EventKind[]),
  } as unknown as ApiClient;
  return state;
}

function renderWith(state: Fake) {
  return render(
    <ApiContext value={state.client}>
      <HealthProblems />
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
