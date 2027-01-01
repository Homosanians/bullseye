import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { act } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { sessionLost } from '../api/sessionLost';
import { AUDIT_ACTIONS, SYSTEM_EVENT_KINDS, type BoxEventModel } from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { chooseOption } from '../test/chooseOption';
import { LiveSocketContext } from '../video/context';
import type { WebSocketLike } from '../video/liveStream';
import { AREAS, type Area } from './areas';
import { Logs } from './Logs';
import { kindLabel } from '../events/eventWords';
import { AUDIT_ACTION_LABEL, actionLabel } from './logLabels';

const area = AREAS.find((candidate) => candidate.id === 'logs') as Area;

/** A socket the test drives by hand, as the server's events socket would. */
class FakeSocket implements WebSocketLike {
  binaryType = '';
  onopen: (() => void) | null = null;
  onmessage: ((event: { data: unknown }) => void) | null = null;
  onclose: ((event: { code: number }) => void) | null = null;
  onerror: (() => void) | null = null;
  closed = false;
  close() {
    this.closed = true;
  }
  say(event: BoxEventModel) {
    act(() => {
      this.onmessage?.({ data: JSON.stringify({ type: 'event', event }) });
    });
  }
  hangUp(code: number) {
    act(() => {
      this.onclose?.({ code });
    });
  }
}

function renderLogs({
  path = '',
  client,
  fetch,
  sockets = [],
}: {
  path?: string;
  client?: ApiClient;
  fetch?: Fetch;
  sockets?: FakeSocket[];
} = {}) {
  const box = createMockControlPlane(Date.now());
  const sent: string[] = [];
  const api =
    client ??
    createApiClient({
      fetch: (input, init) => {
        sent.push(input);
        return (fetch ?? box.fetch)(input, init);
      },
    });
  const open = (): WebSocketLike => {
    const socket = new FakeSocket();
    sockets.push(socket);
    return socket;
  };
  const view = render(
    <ApiContext value={api}>
      <LiveSocketContext value={open}>
        <Logs area={area} path={path} />
      </LiveSocketContext>
    </ApiContext>,
  );
  return { box, sent, sockets, ...view };
}

// A desktop: the filter column sits beside the table from 1024 px (narrower, it is a sheet).
beforeEach(() => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('min-width: 1024px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

const eventsTable = () => screen.findByRole('table', { name: 'Events' });
const bodyRows = (table: HTMLElement) =>
  within(table.querySelector('tbody') as HTMLElement).getAllByRole('row');

function event(id: string, overrides: Partial<BoxEventModel> = {}): BoxEventModel {
  return {
    id,
    source: 'system',
    kind: 'storage_problem',
    cameraId: null,
    severity: 'warning',
    start: new Date().toISOString(),
    end: null,
    message: `Event ${id}`,
    ...overrides,
  };
}

test('the events tab lists events newest first with severity and an open event marked as ongoing', async () => {
  renderLogs();
  const rows = bodyRows(await eventsTable());

  // The mock's newest event is a motion event ten minutes ago; the oldest is the cellar outage.
  expect(rows[0]).toHaveTextContent('Motion');
  expect(rows[rows.length - 1]).toHaveTextContent('Camera offline');
  expect(rows[rows.length - 1]).toHaveTextContent('Cellar was offline for an hour.');

  const tamper = rows.find((row) => row.textContent.includes('Gate: tamper'));
  expect(within(tamper as HTMLElement).getByText('Ongoing')).toBeInTheDocument();
  expect(
    within(tamper as HTMLElement).getByRole('img', { name: /Severity: Warning/ }),
  ).toBeVisible();
  const finished = rows.find((row) => row.textContent.includes('Orchard was offline'));
  expect(within(finished as HTMLElement).queryByText('Ongoing')).not.toBeInTheDocument();
  expect(finished).toHaveTextContent(/Camera offline until \d{1,2}:\d\d/);
  expect(finished).toHaveTextContent(/Today at \d{1,2}:\d\d:\d\d|Yesterday at/);
});

test('the audit tab lists actions with who did them', async () => {
  renderLogs({ path: 'audit' });
  const table = await screen.findByRole('table', { name: 'Audit log' });
  const row = bodyRows(table).find((candidate) =>
    candidate.textContent.includes('Ann watched Gate, main stream.'),
  ) as HTMLElement;

  expect(row).toHaveTextContent('Watched live');
  expect(within(row).getByRole('cell', { name: 'Ann' })).toBeInTheDocument();
  const refused = bodyRows(table).find((candidate) =>
    candidate.textContent.includes('Access refused'),
  );
  expect(refused).toHaveTextContent('Refused');
  expect(refused).toHaveTextContent('(4 times)');
});

test('filters narrow the list and are sent as query parameters', async () => {
  const user = userEvent.setup();
  const { sent } = renderLogs();
  const table = await eventsTable();
  const before = bodyRows(table).length;

  // A kind is chosen under its own source, and the server filters by it.
  const tree = await screen.findByRole('group', { name: 'Event type' });
  for (const name of [/^Camera \(/, /^Camera status \(/, /^Server \(/]) {
    await user.click(within(tree).getByRole('checkbox', { name }));
  }
  await user.click(await screen.findByRole('checkbox', { name: /^Tamper \(/ }));
  await waitFor(() => {
    expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(1);
  });
  expect(
    sent.some((url) => url.includes('source=onvif_profile_t') && url.includes('kind=tamper')),
  ).toBe(true);
  await user.click(screen.getByRole('button', { name: 'Clear filters' }));
  await waitFor(() => {
    expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(before);
  });

  // One camera is a query parameter (every camera is ticked: cleared, then Gate ticked); the time
  // is a pair of bounds.
  await user.click(await screen.findByRole('checkbox', { name: /^All cameras \(/ }));
  await user.click(await screen.findByRole('checkbox', { name: /^Gate \(/ }));
  await waitFor(() => {
    expect(sent.some((url) => url.includes('camera=gate'))).toBe(true);
  });
  await chooseOption('Time', 'Last 24 hours', user);
  await waitFor(() => {
    expect(sent.some((url) => url.includes('camera=gate') && url.includes('from='))).toBe(true);
  });

  // Severity is narrowed here, and does not reach the server.
  await user.click(screen.getByRole('button', { name: 'Clear filters' }));
  await user.click(await screen.findByRole('checkbox', { name: /^Error \(/ }));
  await waitFor(() => {
    for (const row of bodyRows(screen.getByRole('table', { name: 'Events' }))) {
      expect(within(row).getByRole('img', { name: /Severity: Error/ })).toBeVisible();
    }
  });
  expect(sent.some((url) => url.includes('severity'))).toBe(false);
});

test('audit filters by action and outcome, and Select all chooses every action', async () => {
  const user = userEvent.setup();
  const { sent } = renderLogs({ path: 'audit' });
  await screen.findByRole('table', { name: 'Audit log' });

  await user.click(await screen.findByRole('checkbox', { name: /^Signed in \(/ }));
  await waitFor(() => {
    expect(sent.some((url) => url.includes('logs/audit') && url.includes('action=sign_in'))).toBe(
      true,
    );
  });
  await user.click(screen.getByRole('button', { name: 'Select all actions' }));
  for (const action of AUDIT_ACTIONS) {
    expect(
      screen.getByRole('checkbox', { name: new RegExp(`^${AUDIT_ACTION_LABEL[action]} \\(`) }),
    ).toBeChecked();
  }
  await user.click(screen.getByRole('button', { name: 'Clear actions' }));
  await user.click(screen.getByRole('checkbox', { name: /^Refused \(/ }));
  await waitFor(() => {
    expect(sent.some((url) => url.includes('outcome=refused'))).toBe(true);
  });
});

test("audit filters by user: the user's id is sent, the filter is counted and kept in the address", async () => {
  window.location.hash = '#/logs/audit';
  const user = userEvent.setup();
  const { sent } = renderLogs({ path: 'audit' });
  await screen.findByRole('table', { name: 'Audit log' });
  await waitFor(() => {
    expect(sent.some((url) => /\/users$/.test(url))).toBe(true);
  });

  await chooseOption('Who', 'Ann', user);
  await waitFor(() => {
    expect(sent.some((url) => url.includes('logs/audit') && url.includes('actor=ann'))).toBe(true);
  });
  await waitFor(() => {
    const rows = bodyRows(screen.getByRole('table', { name: 'Audit log' }));
    expect(rows.length).toBeGreaterThan(0);
    for (const row of rows) expect(row).toHaveTextContent('Ann');
  });
  expect(window.location.hash).toBe('#/logs/audit?user=ann');
  expect(screen.getByRole('button', { name: 'Clear filters' })).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Hide filters' }));
  expect(screen.getByText('1 filter set')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Show filters' }));

  // Anyone again asks for every actor, the server's own actions among them.
  const asked = sent.length;
  await chooseOption('Who', 'Anyone', user);
  await waitFor(() => {
    expect(sent.slice(asked).some((url) => url.includes('logs/audit'))).toBe(true);
  });
  expect(sent.slice(asked).some((url) => url.includes('actor='))).toBe(false);
  expect(window.location.hash).toBe('#/logs/audit');
  expect(screen.queryByRole('button', { name: 'Clear filters' })).not.toBeInTheDocument();
  window.location.hash = '';
});

test('a link to the audit tab with a user opens with that user chosen', async () => {
  const { sent } = renderLogs({ path: 'audit?user=ben' });
  await screen.findByRole('table', { name: 'Audit log' });
  await waitFor(() => {
    expect(screen.getByRole('combobox', { name: 'Who' })).toHaveTextContent('Ben');
  });
  expect(sent.some((url) => url.includes('logs/audit') && url.includes('actor=ben'))).toBe(true);
  expect(sent.some((url) => url.includes('logs/audit') && !url.includes('actor='))).toBe(false);
});

test("a token's lines say that an access token did them, by its name", async () => {
  const { fetch } = createMockControlPlane(Date.now(), { accessTokens: 'demo' });
  renderLogs({ path: 'audit', fetch });
  const table = await screen.findByRole('table', { name: 'Audit log' });
  const row = bodyRows(table).find((candidate) =>
    candidate.textContent.includes('Home automation switched the mode to Away.'),
  ) as HTMLElement;

  expect(within(row).getByText('Access token')).toBeInTheDocument();
  expect(within(row).queryByText('Server')).not.toBeInTheDocument();
  expect(within(row).getByText('Home automation')).toBeInTheDocument();
});

test("a module's lines say that a module did them, by its name, beside everyone else's", async () => {
  const { fetch } = createMockControlPlane(Date.now(), { accessTokens: 'demo' });
  const over: typeof fetch = async (input, init) => {
    const response = await fetch(input, init);
    if (!input.includes('logs/audit')) return response;
    const body = (await response.json()) as { items: Record<string, unknown>[] };
    const line = {
      ...body.items[0],
      id: 'by-module',
      actorKind: 'module',
      actorName: 'Door contact',
      description: 'Door contact switched the mode to Away.',
    };
    const nameless = { ...line, id: 'nameless', actorName: null, description: 'It was refused.' };
    return Response.json({ ...body, items: [line, nameless, ...body.items] });
  };
  renderLogs({ path: 'audit', fetch: over });
  const table = await screen.findByRole('table', { name: 'Audit log' });
  const rowOf = (words: string) =>
    bodyRows(table).find((row) => row.textContent.includes(words)) as HTMLElement;

  const row = rowOf('Door contact switched the mode to Away.');
  expect(within(row).getByText('Module')).toBeInTheDocument();
  expect(within(row).getByText('Door contact')).toBeInTheDocument();
  expect(within(row).queryByText('Server')).not.toBeInTheDocument();
  expect(within(rowOf('It was refused.')).queryByText('Server')).not.toBeInTheDocument();
  expect(rowOf('Home automation switched the mode to Away.')).toBeInTheDocument();
});

test("a link to a token's lines names the token in the filter, and lists its lines alone", async () => {
  const { fetch } = createMockControlPlane(Date.now(), { accessTokens: 'demo' });
  const [token] = await createApiClient({ fetch }).listAccessTokens();
  renderLogs({ path: `audit?user=${token?.id ?? ''}`, fetch });
  const table = await screen.findByRole('table', { name: 'Audit log' });

  await waitFor(() => {
    expect(screen.getByRole('combobox', { name: 'Who' })).toHaveTextContent('Home automation');
  });
  expect(bodyRows(table)).toHaveLength(1);
});

/** The mocked server with a token that was revoked: its lines are there, the token is in no list. */
async function revokedToken(lines: boolean) {
  const { fetch } = createMockControlPlane(Date.now(), { accessTokens: 'demo' });
  const [token] = await createApiClient({ fetch }).listAccessTokens();
  const over: typeof fetch = async (input, init) => {
    if (input.endsWith('/access-tokens')) return Response.json({ items: [] });
    if (!lines && input.includes('logs/audit')) return Response.json({ items: [] });
    return fetch(input, init);
  };
  return { id: token?.id ?? '', fetch: over };
}

test('a token that is revoked is named in the filter by its lines', async () => {
  const { id, fetch } = await revokedToken(true);
  renderLogs({ path: `audit?user=${id}`, fetch });
  const table = await screen.findByRole('table', { name: 'Audit log' });
  await waitFor(() => {
    expect(bodyRows(table)).toHaveLength(1);
  });
  expect(screen.getByRole('combobox', { name: 'Who' })).toHaveTextContent('Home automation');
});

test('with no name to be had the filter says so in words, never by an id', async () => {
  const { id, fetch } = await revokedToken(false);
  renderLogs({ path: `audit?user=${id}`, fetch });
  const who = await screen.findByRole('combobox', { name: 'Who' });
  expect(who).toHaveTextContent('One user or access token');
  expect(document.body).not.toHaveTextContent(id);
});

test('the events tab has no user filter and never sends one', async () => {
  const { sent } = renderLogs({ path: '?user=ann' });
  await eventsTable();
  expect(screen.queryByRole('combobox', { name: 'Who' })).not.toBeInTheDocument();
  expect(sent.some((url) => url.includes('actor='))).toBe(false);
  expect(sent.some((url) => url.includes('/users'))).toBe(false);
});

test('a new event over the stream appears at the top', async () => {
  const { sockets } = renderLogs();
  await eventsTable();
  await waitFor(() => {
    expect(sockets).toHaveLength(1);
  });
  const socket = sockets[0] as FakeSocket;
  act(() => socket.onopen?.());

  socket.say(event('stream-1', { message: 'The disk is full.' }));
  const first = bodyRows(await eventsTable())[0] as HTMLElement;
  expect(first).toHaveTextContent('Storage problem');
  expect(first).toHaveTextContent('The disk is full.');

  // An update of the same event replaces its row instead of adding one.
  const count = bodyRows(await eventsTable()).length;
  socket.say(event('stream-1', { message: 'The disk is full.', end: new Date().toISOString() }));
  expect(bodyRows(await eventsTable())).toHaveLength(count);
});

test("Bullseye's detections carry the timeline's tinted glyph, and its plain motion none", async () => {
  const { sockets } = renderLogs();
  await eventsTable();
  await waitFor(() => {
    expect(sockets).toHaveLength(1);
  });
  const socket = sockets[0] as FakeSocket;
  act(() => socket.onopen?.());
  const at = new Date().toISOString();
  const camera = { cameraId: 'gate', severity: 'info' as const, start: at };
  socket.say(event('motion', { ...camera, source: 'server_motion', kind: 'motion' }));
  socket.say(event('ours', { ...camera, source: 'server_analytics', kind: 'person' }));
  const [ours, motion] = bodyRows(await eventsTable()) as [HTMLElement, HTMLElement];
  const glyphs = (row: HTMLElement) =>
    [...row.querySelectorAll('[data-fill]')].map(
      (glyph) =>
        `${glyph.getAttribute('data-kind-icon') ?? 'swatch'}/${glyph.getAttribute('data-fill') ?? ''}`,
    );
  // The source's swatch and the kind's pictogram, both tinted.
  expect(glyphs(ours)).toEqual(['swatch/tinted', 'person/tinted']);
  expect(ours).toHaveTextContent('Bullseye detections');
  expect(glyphs(motion)).toEqual([]);
});

test('an event the longest-event limit ended says so, and one its camera ended does not', async () => {
  const { sockets } = renderLogs();
  await eventsTable();
  await waitFor(() => {
    expect(sockets).toHaveLength(1);
  });
  const socket = sockets[0] as FakeSocket;
  act(() => socket.onopen?.());
  const ended = new Date().toISOString();

  socket.say(event('cut-1', { message: 'Gate: motion', end: ended, ended: 'cap' }));
  const first = bodyRows(await eventsTable())[0] as HTMLElement;
  expect(within(first).getByText('Ended by the limit')).toBeInTheDocument();

  socket.say(event('plain-1', { message: 'Yard: motion', end: ended }));
  const plain = bodyRows(await eventsTable())[0] as HTMLElement;
  expect(plain).toHaveTextContent('Yard: motion');
  expect(within(plain).queryByText('Ended by the limit')).not.toBeInTheDocument();
});

test('the stream reconnects after 4002, goes through the session flow on 4401, and closes on unmount', async () => {
  const lost = vi.fn();
  const stop = sessionLost.subscribe(lost);
  const { sockets, unmount } = renderLogs();
  await eventsTable();
  await waitFor(() => {
    expect(sockets).toHaveLength(1);
  });

  (sockets[0] as FakeSocket).hangUp(4002);
  await waitFor(() => {
    expect(sockets).toHaveLength(2);
  });
  expect(lost).not.toHaveBeenCalled();

  (sockets[1] as FakeSocket).hangUp(4401);
  expect(lost).toHaveBeenCalledTimes(1);
  expect(sockets).toHaveLength(2);

  stop();
  unmount();
});

test('after a reconnect the list is read again quietly, and events outside the filters are ignored', async () => {
  const user = userEvent.setup();
  const { sockets, sent } = renderLogs();
  const table = await eventsTable();
  await waitFor(() => {
    expect(sockets).toHaveLength(1);
  });
  const socket = sockets[0] as FakeSocket;
  act(() => socket.onopen?.());
  const rowsBefore = bodyRows(table).length;
  const asked = () => sent.filter((url) => url.includes('/events?')).length;
  const askedBefore = asked();

  // The connection drops and comes back: the list is asked for again, and is never blank in between.
  socket.hangUp(4002);
  await waitFor(() => {
    expect(sockets).toHaveLength(2);
  });
  act(() => (sockets[1] as FakeSocket).onopen?.());
  await waitFor(() => {
    expect(asked()).toBeGreaterThan(askedBefore);
  });
  expect(screen.queryByText(/^Loading events/)).not.toBeInTheDocument();
  expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(rowsBefore);

  // With Error chosen, a warning from the stream does not show, and an error does.
  await user.click(await screen.findByRole('checkbox', { name: /^Error \(/ }));
  await waitFor(() => {
    for (const row of bodyRows(screen.getByRole('table', { name: 'Events' }))) {
      expect(within(row).getByRole('img', { name: /Severity: Error/ })).toBeVisible();
    }
  });
  const errors = bodyRows(screen.getByRole('table', { name: 'Events' })).length;
  const live = sockets[1] as FakeSocket;
  live.say(event('w1', { severity: 'warning', message: 'A warning.' }));
  expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(errors);
  live.say(event('e1', { severity: 'error', message: 'An error.' }));
  expect(bodyRows(screen.getByRole('table', { name: 'Events' }))[0]).toHaveTextContent('An error.');
});

test('a failed load more keeps the rows and offers a retry', async () => {
  const user = userEvent.setup();
  let failing = true;
  const client = {
    listDevices: () => Promise.resolve([]),
    listEventKinds: () => Promise.resolve([]),
    eventsSocketUrl: () => 'ws://box/events/stream',
    listEventsPage: (query: { before?: string }) => {
      if (query.before === undefined) {
        return Promise.resolve({
          items: Array.from({ length: 50 }, (_, index) => event(`e${index + 1}`)),
        });
      }
      if (failing) return Promise.reject(new Error('down'));
      if (query.before === 'e50') return Promise.resolve({ items: [event('e51')] });
      return Promise.resolve({ items: [] });
    },
  } as unknown as ApiClient;
  renderLogs({ client });

  expect(bodyRows(await eventsTable())).toHaveLength(50);
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('More could not be loaded');
  expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(50);

  failing = false;
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  await waitFor(() => {
    expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(51);
  });
});

test('the socket is closed when the screen goes away', async () => {
  const { sockets, unmount } = renderLogs();
  await eventsTable();
  await waitFor(() => {
    expect(sockets).toHaveLength(1);
  });
  unmount();
  expect((sockets[0] as FakeSocket).closed).toBe(true);
});

test('every audit action has a label', () => {
  const labels = new Set<string>();
  for (const action of AUDIT_ACTIONS) {
    const label = AUDIT_ACTION_LABEL[action];
    expect(label.trim(), action).not.toBe('');
    expect(actionLabel(action)).toBe(label);
    labels.add(label);
  }
  // One label per action, and none repeated.
  expect(labels.size).toBe(AUDIT_ACTIONS.length);
  expect(Object.keys(AUDIT_ACTION_LABEL).sort()).toEqual([...AUDIT_ACTIONS].sort());
  expect(SYSTEM_EVENT_KINDS.map(kindLabel)).toEqual([
    'Camera offline',
    'Recorder not answering',
    'Bullseye was down',
    'Storage problem',
    'Stream down',
    'Stream keeps dropping',
    'Low quality only',
    'Recording gaps',
    'Cameras down together',
    'Automatic update',
    'Access token expiring',
  ]);
});

test('load more pages by the last id', async () => {
  const user = userEvent.setup();
  const asked: (string | undefined)[] = [];
  const page = (from: number, count: number) =>
    Array.from({ length: count }, (_, index) => event(`e${from + index}`));
  const client = {
    listDevices: () => Promise.resolve([]),
    listEventKinds: () => Promise.resolve([]),
    eventsSocketUrl: () => 'ws://box/events/stream',
    listEventsPage: (query: { before?: string }) => {
      asked.push(query.before);
      if (query.before === undefined) return Promise.resolve({ items: page(1, 50) });
      if (query.before === 'e50') return Promise.resolve({ items: page(51, 3) });
      return Promise.resolve({ items: [] });
    },
  } as unknown as ApiClient;
  renderLogs({ client });

  expect(bodyRows(await eventsTable())).toHaveLength(50);
  await user.click(screen.getByRole('button', { name: 'Load more' }));
  await waitFor(() => {
    expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(53);
  });
  // The second request asks past the last row it had, not for an offset; the empty answer ends the log.
  expect(asked.slice(0, 2)).toEqual([undefined, 'e50']);
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument();
  });
});

test('a short page does not end the log: it goes on from the last row until an empty answer', async () => {
  const asked: (string | undefined)[] = [];
  const client = {
    listDevices: () => Promise.resolve([]),
    listEventKinds: () => Promise.resolve([]),
    eventsSocketUrl: () => 'ws://box/events/stream',
    listEventsPage: (query: { before?: string }) => {
      asked.push(query.before);
      if (query.before === undefined) return Promise.resolve({ items: [event('a1'), event('a2')] });
      if (query.before === 'a2') return Promise.resolve({ items: [event('a3')] });
      return Promise.resolve({ items: [] });
    },
  } as unknown as ApiClient;
  renderLogs({ client });

  await waitFor(() => {
    expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(3);
  });
  expect(asked).toEqual([undefined, 'a2', 'a3']);
  expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument();
});

test('an empty answer with a next goes on from next: rows hidden from a restricted user do not end the log', async () => {
  const asked: (string | undefined)[] = [];
  const client = {
    listDevices: () => Promise.resolve([]),
    listEventKinds: () => Promise.resolve([]),
    eventsSocketUrl: () => 'ws://box/events/stream',
    listEventsPage: (query: { before?: string }) => {
      asked.push(query.before);
      if (query.before === undefined) return Promise.resolve({ items: [], next: 'h250' });
      if (query.before === 'h250') return Promise.resolve({ items: [], next: 'h500' });
      if (query.before === 'h500') return Promise.resolve({ items: [event('v1')] });
      return Promise.resolve({ items: [] });
    },
  } as unknown as ApiClient;
  renderLogs({ client });

  await waitFor(() => {
    expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(1);
  });
  expect(asked.slice(0, 3)).toEqual([undefined, 'h250', 'h500']);
});

test('the mock names where its scan stopped when a restricted user has hidden rows', async () => {
  const box = createMockControlPlane(Date.now(), { as: 'live' });
  const api = createApiClient({ fetch: box.fetch });
  const all = (await api.listEvents({ limit: 500 })).map((row) => row.id);
  expect(all.length).toBeGreaterThan(0);

  // After the last row this user sees, five rows in a row are hidden: the answer holds nothing but says
  // where its scan stopped. Reading on from the last row it had would stop here and could not tell
  // that anything is behind; the scan must go on from `next`.
  const lastVisible = all[all.length - 1] as string;
  const first = await api.listEventsPage({ limit: 1, before: lastVisible });
  expect(first.items).toHaveLength(0);
  expect(first.next).toBeDefined();
  expect(first.next).not.toBe(lastVisible);

  const seen: string[] = [];
  let page = await api.listEventsPage({ limit: 1 });
  for (let guard = 0; guard < 30; guard++) {
    seen.push(...page.items.map((row) => row.id));
    const before = page.next ?? page.items[page.items.length - 1]?.id;
    if (before === undefined) break;
    page = await api.listEventsPage({ limit: 1, before });
  }
  expect(seen).toEqual(all);
});

test('a non-admin cannot open the logs', () => {
  const listEvents = vi.fn();
  const listEventsPage = vi.fn();
  const client = { listEvents, listEventsPage } as unknown as ApiClient;
  render(
    <ApiContext value={client}>
      <AsAdmin me={{ ...ADMIN_ME, isAdmin: false, permissions: ['live', 'playback'] }}>
        <Logs area={area} path="" />
      </AsAdmin>
    </ApiContext>,
  );

  expect(screen.getByText('The logs are for administrators.')).toBeInTheDocument();
  expect(screen.queryByRole('table')).not.toBeInTheDocument();
  expect(listEventsPage).not.toHaveBeenCalled();
});

test('the events tab filters by the Event type tree, and the filters are in the address', async () => {
  const user = userEvent.setup();
  const { sent } = renderLogs();
  const table = await eventsTable();
  const all = bodyRows(table).length;
  const tree = await screen.findByRole('group', { name: 'Event type' });

  // Every type starts ticked: clearing the others leaves a whole group, here the status reports.
  await user.click(within(tree).getByRole('checkbox', { name: /^Camera \(/ }));
  await user.click(within(tree).getByRole('checkbox', { name: /^Server \(/ }));
  await waitFor(() => {
    const rows = bodyRows(screen.getByRole('table', { name: 'Events' }));
    expect(rows.length).toBeGreaterThan(0);
    expect(rows.length).toBeLessThan(all);
    for (const row of rows) expect(row).toHaveTextContent('Camera status');
  });
  // The server is asked for the one wire source the group is in; the class is kept here.
  expect(sent.some((url) => url.includes('source=onvif_profile_t'))).toBe(true);
  expect(window.location.hash).toBe('#/logs?group=camera-status');

  // A kind taken out of the whole group leaves the others, as kinds.
  await user.click(within(tree).getByRole('checkbox', { name: /^Restart \(/ }));
  await waitFor(() => {
    expect(window.location.hash).not.toContain('group=');
  });
  expect(within(tree).getByRole('checkbox', { name: /^Camera status \(/ })).toBePartiallyChecked();

  // Pressed while mixed it is whole again, pressed once more it is cleared; then one kind and a camera.
  await user.click(within(tree).getByRole('checkbox', { name: /^Camera status \(/ }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/logs?group=camera-status');
  });
  await user.click(within(tree).getByRole('checkbox', { name: /^Camera status \(/ }));
  await user.click(within(tree).getByRole('checkbox', { name: /^CPU usage \(/ }));
  await waitFor(() => {
    expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(1);
  });
  await user.click(await screen.findByRole('checkbox', { name: /^All cameras \(/ }));
  await user.click(await screen.findByRole('checkbox', { name: /^Gate \(/ }));
  await waitFor(() => {
    expect(window.location.hash).toBe(
      '#/logs?kind=onvif_profile_t.vendor.Monitoring%2FProcessorUsage&camera=gate',
    );
  });
});

test('an older address with a whole source opens with the groups of that source', async () => {
  renderLogs({ path: '?source=onvif_profile_t&camera=gate' });
  const tree = await screen.findByRole('group', { name: 'Event type' });
  // The camera's alarms and its status reports share that source: both groups are ticked.
  expect(within(tree).getByRole('checkbox', { name: /^Camera \(/ })).toBeChecked();
  expect(within(tree).getByRole('checkbox', { name: /^Camera status \(/ })).toBeChecked();
  expect(within(tree).getByRole('checkbox', { name: /^Server \(/ })).not.toBeChecked();
});

test('an older address with a source and a kind is that kind', async () => {
  renderLogs({ path: '?source=onvif_profile_t&kind=onvif_profile_t.tamper&camera=gate' });
  const rows = bodyRows(await eventsTable());
  expect(rows).toHaveLength(1);
  expect(rows[0]).toHaveTextContent('Tamper');
  expect(await screen.findByRole('checkbox', { name: /^Tamper \(/ })).toBeChecked();
  expect(screen.getByRole('checkbox', { name: /^Camera \(/ })).toBePartiallyChecked();
});

test('the source and the kind are two cells', async () => {
  renderLogs();
  const table = await eventsTable();
  const headers = within(table)
    .getAllByRole('columnheader')
    .map((header) => header.textContent);
  expect(headers).toEqual(expect.arrayContaining(['Source', 'Kind']));
  const row = bodyRows(table).find((one) => one.textContent.includes('Gate: tamper'));
  expect(row).toBeDefined();
  const cells = within(row as HTMLElement)
    .getAllByRole('cell')
    .map((cell) => cell.textContent.trim());
  expect(cells).toContain('Camera');
  expect(cells.some((cell) => cell.startsWith('Tamper'))).toBe(true);
  // Never one cell holding both.
  expect(cells.some((cell) => cell.includes('Camera') && cell.includes('Tamper'))).toBe(false);
});

test('no event type filter has every type ticked, and ticking all again is the clean address', async () => {
  const user = userEvent.setup();
  window.location.hash = '';
  renderLogs();
  const table = await eventsTable();
  const all = bodyRows(table).length;
  const tree = await screen.findByRole('group', { name: 'Event type' });
  expect(screen.queryByText('All event types')).not.toBeInTheDocument();
  // Ticked = shown: every group and kind is ticked, camera status reports included.
  for (const name of [/^Camera \(/, /^Camera status \(/, /^Server \(/]) {
    expect(within(tree).getByRole('checkbox', { name })).toBeChecked();
  }
  expect(screen.getAllByText('Camera status').length).toBeGreaterThan(1);
  expect(window.location.hash).not.toContain('group=');

  // Some: clearing a group leaves the others ticked.
  await user.click(within(tree).getByRole('checkbox', { name: /^Server \(/ }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/logs?group=camera&group=camera-status');
  });
  expect(within(tree).getByRole('checkbox', { name: /^Server \(/ })).not.toBeChecked();
  // Ticking it again is no filter: the clean address.
  await user.click(within(tree).getByRole('checkbox', { name: /^Server \(/ }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/logs');
  });
  expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(all);

  // None: every group cleared is no event type, and the server is not asked.
  for (const name of [/^Camera \(/, /^Camera status \(/, /^Server \(/]) {
    await user.click(within(tree).getByRole('checkbox', { name }));
  }
  await waitFor(() => {
    expect(window.location.hash).toBe('#/logs?group=');
  });
  expect(await screen.findByText(/^No event type chosen/)).toBeInTheDocument();
  expect(within(tree).getByRole('checkbox', { name: /^Server \(/ })).not.toBeChecked();
});

test('an older address with an empty group is no event type chosen', async () => {
  renderLogs({ path: '?group=' });
  expect(await screen.findByText(/^No event type chosen/)).toBeInTheDocument();
  const tree = await screen.findByRole('group', { name: 'Event type' });
  expect(within(tree).getByRole('checkbox', { name: /^Camera \(/ })).not.toBeChecked();
});

test('on a tablet the table keeps the width and the filters open in a sheet', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: false,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  const user = userEvent.setup();
  renderLogs();
  await eventsTable();
  expect(screen.queryByRole('region', { name: 'Log filters' })).toBeNull();
  await user.click(screen.getByRole('button', { name: /^Filters/ }));
  const sheet = await screen.findByRole('dialog', { name: 'Filters' });
  // Search's order: Cameras, then Event type, then Severity.
  const headings = within(sheet)
    .getAllByRole('heading', { level: 3 })
    .map((heading) => heading.textContent);
  expect(headings.slice(0, 3)).toEqual(['Cameras', 'Event type', 'Severity']);
});

test('every camera is ticked with no filter, and all cameras clears them to show nothing and ticks them again', async () => {
  const user = userEvent.setup();
  renderLogs();
  const table = await eventsTable();
  const every = bodyRows(table).length;
  const tree = await screen.findByRole('group', { name: 'Cameras' });
  const all = within(tree).getByRole('checkbox', { name: /^All cameras \(\d+\)$/ });
  // Ticked is shown: no camera filter ticks every box, and no line says "All cameras".
  expect(all).toBeChecked();
  for (const box of within(tree).getAllByRole('checkbox')) expect(box).toBeChecked();
  expect(screen.queryByText('All cameras', { selector: 'p' })).toBeNull();

  await user.click(within(tree).getByRole('checkbox', { name: /^Gate \(/ }));
  await waitFor(() => {
    expect(all).toBePartiallyChecked();
  });
  expect(window.location.hash).toContain('camera=yard');
  expect(window.location.hash).not.toContain('camera=gate');

  // Mixed, it ticks the rest, which is no camera filter again; ticked, it clears them all, which
  // shows no entry until a camera is ticked again.
  await user.click(all);
  await waitFor(() => {
    expect(window.location.hash).not.toContain('camera=');
  });
  expect(all).toBeChecked();
  await user.click(all);
  await waitFor(() => {
    expect(window.location.hash).toBe('#/logs?camera=');
  });
  for (const box of within(tree).getAllByRole('checkbox')) expect(box).not.toBeChecked();
  expect(await screen.findByText(/^No camera chosen/)).toBeInTheDocument();
  await user.click(all);
  await waitFor(() => {
    expect(bodyRows(screen.getByRole('table', { name: 'Events' }))).toHaveLength(every);
  });
  expect(window.location.hash).toBe('#/logs');
});

test('an older address that names a camera still ticks that camera alone', async () => {
  renderLogs({ path: '?camera=gate' });
  const tree = await screen.findByRole('group', { name: 'Cameras' });
  await waitFor(() => {
    expect(within(tree).getByRole('checkbox', { name: /^Gate \(/ })).toBeChecked();
  });
  expect(within(tree).getByRole('checkbox', { name: /^Yard \(/ })).not.toBeChecked();
});

test('While the first page of events is on its way, the log shows skeleton rows and says it is loading', async () => {
  const box = createMockControlPlane(Date.now());
  let answer: (() => void) | null = null;
  renderLogs({
    fetch: async (input, init) => {
      if (input.includes('/events?') && answer === null) {
        await new Promise<void>((resolve) => (answer = resolve));
      }
      return box.fetch(input, init);
    },
  });

  const group = await screen.findByTestId('skeleton-group');
  expect(group).toHaveAttribute('aria-busy', 'true');
  expect(group).toHaveAccessibleName('Events');
  expect(within(group).queryByRole('status')).toBeNull();
  expect(within(group).getAllByTestId('skeleton-bone').length).toBeGreaterThan(8);

  act(() => answer?.());
  await eventsTable();
  expect(screen.queryByTestId('skeleton-group')).not.toBeInTheDocument();
});

test('what an administrator did to a token is among its lines, and does not name the filter after them', async () => {
  const { fetch } = createMockControlPlane(Date.now(), { accessTokens: 'demo' });
  const api = createApiClient({ fetch });
  const { token } = await api.createAccessToken({
    name: 'Porch light',
    rights: ['read'],
    cameras: null,
    expiresInDays: null,
  });
  await api.revokeAccessToken(token.id);
  renderLogs({ path: `audit?user=${token.id}`, fetch });
  const table = await screen.findByRole('table', { name: 'Audit log' });
  await waitFor(() => {
    expect(bodyRows(table)).toHaveLength(2);
  });
  expect(table).toHaveTextContent('Admin revoked the access token Porch light.');
  expect(screen.getByRole('combobox', { name: 'Who' })).toHaveTextContent(
    'One user or access token',
  );
});
