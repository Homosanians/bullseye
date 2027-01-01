import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { runInNewContext } from 'node:vm';
import { expect, test } from 'vitest';

/*
 * public/sw.js is plain JavaScript with no build step, so the test loads the file as it is into a
 * stand-in for a service worker's global and drives the events the browser would.
 */

const SCOPE = 'https://box.example/bullseye/';

interface Shown {
  title: string;
  options: { body: string; tag?: string; icon: string; image?: string; data: { path: string } };
}

interface Client {
  url: string;
  focused: boolean;
  navigatedTo: string | null;
  visibilityState: string;
  messages: unknown[];
  postMessage: (message: unknown, transfer?: MessagePort[]) => void;
  focus: () => Promise<Client>;
  navigate: (to: string) => Promise<Client>;
}

function openClient(
  url: string,
  {
    steerable = true,
    visibilityState = 'visible',
    /** A page of this version takes the path itself and says so; an older one knows no such message. */
    answers = false,
  } = {},
): Client {
  const client: Client = {
    url,
    focused: false,
    navigatedTo: null,
    visibilityState,
    messages: [],
    postMessage: (message, transfer) => {
      client.messages.push(message);
      if (answers) transfer?.[0]?.postMessage(true);
    },
    focus: () => {
      client.focused = true;
      return Promise.resolve(client);
    },
    navigate: (to) => {
      if (!steerable) return Promise.reject(new Error('not controlled'));
      client.navigatedTo = to;
      return Promise.resolve(client);
    },
  };
  return client;
}

function load(windows: Client[] = []) {
  const listeners = new Map<string, (event: unknown) => void>();
  const shown: Shown[] = [];
  const opened: string[] = [];
  const closed: boolean[] = [];
  const waits: Promise<unknown>[] = [];
  const fake = {
    registration: {
      scope: SCOPE,
      showNotification: (title: string, options: Shown['options']) => {
        shown.push({ title, options });
        return Promise.resolve();
      },
    },
    clients: {
      matchAll: () => Promise.resolve(windows),
      openWindow: (url: string) => {
        opened.push(url);
        return Promise.resolve(null);
      },
      claim: () => Promise.resolve(),
    },
    skipWaiting: () => undefined,
    addEventListener: (type: string, listener: (event: unknown) => void) => {
      listeners.set(type, listener);
    },
  };
  const code = readFileSync(resolve(process.cwd(), 'public/sw.js'), 'utf8');
  runInNewContext(code, {
    self: fake,
    URL,
    MessageChannel,
    clearTimeout,
    // The wait for a page that does not answer, which no test needs to sit out.
    setTimeout: (then: () => void) => setTimeout(then, 20),
  });
  const waitUntil = (promise: Promise<unknown>) => {
    waits.push(promise);
  };
  return {
    listeners,
    shown,
    opened,
    closed,
    push: async (data: string | null) => {
      listeners.get('push')?.({
        waitUntil,
        data: data === null ? null : { json: () => JSON.parse(data) as unknown },
      });
      await Promise.all(waits);
    },
    click: async (path: unknown) => {
      listeners.get('notificationclick')?.({
        waitUntil,
        notification: { data: { path }, close: () => closed.push(true) },
      });
      await Promise.all(waits);
    },
  };
}

test('sw: a push shows a notification with its title, body and tag', async () => {
  const worker = load();

  await worker.push(
    JSON.stringify({
      v: 1,
      title: 'Gate is offline',
      body: 'No video since 08:12.',
      path: '#/devices/gate',
      eventId: 'evt-7',
      at: '2026-10-22T08:12:00Z',
    }),
  );

  expect(worker.shown).toEqual([
    {
      title: 'Gate is offline',
      options: {
        body: 'No video since 08:12.',
        tag: 'evt-7',
        icon: 'icons/192.png',
        data: { path: '#/devices/gate' },
      },
    },
  ]);
});

test('sw: a push that does not parse still shows a notice', async () => {
  const worker = load();

  await worker.push('this is not json');
  await worker.push(null);

  expect(worker.shown.map((one) => [one.title, one.options.body])).toEqual([
    ['Bullseye', 'Open Bullseye to see more.'],
    ['Bullseye', 'Open Bullseye to see more.'],
  ]);
});

test('sw: a camera event push shows its still, at the app address, and a push without one shows none', async () => {
  const worker = load();
  const notice = { v: 1, title: 'Person at Gate', body: '3:05 PM', path: '#/devices/gate' };

  await worker.push(
    JSON.stringify({
      ...notice,
      image: 'api/v1/devices/gate/footage/still?at=1792836002000&stream=sub',
    }),
  );
  await worker.push(JSON.stringify(notice));

  expect(worker.shown[0]?.options.image).toBe(
    `${SCOPE}api/v1/devices/gate/footage/still?at=1792836002000&stream=sub`,
  );
  expect(worker.shown[1]?.options).not.toHaveProperty('image');
});

test('sw: a still on another origin is never asked for', async () => {
  const worker = load();

  await worker.push(
    JSON.stringify({ v: 1, title: 'T', body: 'B', image: 'https://elsewhere.example/x.jpg' }),
  );
  await worker.push(
    JSON.stringify({ v: 1, title: 'T', body: 'B', image: '//elsewhere.example/x.jpg' }),
  );

  expect(worker.shown.map((one) => one.options.image)).toEqual([undefined, undefined]);
});

test('sw: a click opens the app at the notice path', async () => {
  const worker = load();

  await worker.click('#/devices/gate?at=1');

  expect(worker.closed).toEqual([true]);
  expect(worker.opened).toEqual([`${SCOPE}#/devices/gate?at=1`]);
});

test('sw: a click hands the path to the page that is open, which goes there itself', async () => {
  const app = openClient(`${SCOPE}#/live`, { answers: true });
  const worker = load([app]);

  await worker.click('#/devices/gate');

  expect(app.focused).toBe(true);
  expect(app.messages).toEqual([{ open: '#/devices/gate' }]);
  expect(app.navigatedTo).toBeNull();
  expect(worker.opened).toEqual([]);
});

test('sw: a click moves a window whose page does not answer to the notice path', async () => {
  const elsewhere = openClient('https://other.example/');
  const app = openClient(`${SCOPE}#/live`);
  const worker = load([elsewhere, app]);

  await worker.click('#/devices/gate');

  expect(app.focused).toBe(true);
  expect(app.navigatedTo).toBe(`${SCOPE}#/devices/gate`);
  expect(elsewhere.focused).toBe(false);
  expect(worker.opened).toEqual([]);
});

test('sw: a click on a window it cannot steer sends the path to it and opens nothing', async () => {
  const app = openClient(`${SCOPE}#/live`, { steerable: false });
  const worker = load([app]);

  await worker.click('#/devices/gate');

  expect(app.messages).toEqual([{ open: '#/devices/gate' }, { path: '#/devices/gate' }]);
  expect(worker.opened).toEqual([]);
});

test('sw: a click with no path only brings the app to the front', async () => {
  const app = openClient(`${SCOPE}#/live`);
  const worker = load([app]);

  await worker.click('');

  expect(app.focused).toBe(true);
  expect(app.navigatedTo).toBeNull();
  expect(app.messages).toEqual([]);
  expect(worker.opened).toEqual([]);
});

test('sw: a click prefers the window that can be seen', async () => {
  const hidden = openClient(`${SCOPE}#/live`, { visibilityState: 'hidden' });
  const seen = openClient(`${SCOPE}#/cases`);
  const worker = load([hidden, seen]);

  await worker.click('#/devices/gate');
  expect(hidden.navigatedTo).toBeNull();

  expect(seen.navigatedTo).toBe(`${SCOPE}#/devices/gate`);
});

test('sw: the worker has no fetch handler', () => {
  const worker = load();

  expect([...worker.listeners.keys()].sort()).toEqual([
    'activate',
    'install',
    'notificationclick',
    'push',
  ]);
  expect(worker.listeners.has('fetch')).toBe(false);
});
