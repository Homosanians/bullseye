/*
 * Bullseye's service worker. It does one job: show a notification when the box sends a push, and
 * open the app at the right place when the notification is tapped.
 *
 * It has no fetch handler on purpose: nothing is cached, so the app never runs stale and an API
 * answer is never kept. It makes no request of its own to any origin. A new copy of this file
 * takes over at once, since there is no cache whose layout could differ between versions.
 */

/* The payload the box sends: {"v":1,"title":"...","body":"...","path":"#/devices/gate","eventId":"...","at":"..."} */
const FALLBACK_TITLE = 'Bullseye';
const FALLBACK_BODY = 'Open Bullseye to see more.';

self.addEventListener('install', () => {
  self.skipWaiting();
});

self.addEventListener('activate', (event) => {
  event.waitUntil(self.clients.claim());
});

function readPayload(event) {
  try {
    const payload = event.data ? event.data.json() : null;
    if (payload && typeof payload === 'object') return payload;
  } catch {
    // Not JSON: the fallback text is shown.
  }
  return null;
}

function text(value) {
  return typeof value === 'string' && value !== '' ? value : null;
}

/*
 * The picture of a camera event: the box's still, an address relative to the app. The browser
 * fetches it with the session's cookie (a same-origin request of this worker), so it is resolved
 * against the scope and kept only when it stays on this origin: the worker asks nothing of any
 * other.
 */
function stillAddress(relative) {
  if (!relative) return null;
  try {
    const url = new URL(relative, self.registration.scope);
    return url.origin === new URL(self.registration.scope).origin ? url.href : null;
  } catch {
    return null;
  }
}

self.addEventListener('push', (event) => {
  const payload = readPayload(event);
  const title = (payload && text(payload.title)) || FALLBACK_TITLE;
  const body = (payload && text(payload.body)) || FALLBACK_BODY;
  const options = {
    body,
    icon: 'icons/192.png',
    data: { path: (payload && text(payload.path)) || '' },
  };
  const tag = payload && text(payload.eventId);
  if (tag) options.tag = tag;
  const image = stillAddress(payload && text(payload.image));
  if (image) options.image = image;
  // An important notice in the person's quiet hours: shown without a sound.
  if (payload && payload.silent === true) options.silent = true;
  event.waitUntil(self.registration.showNotification(title, options));
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  const data = event.notification.data;
  const path = data && typeof data.path === 'string' ? data.path : '';
  event.waitUntil(openAt(path));
});

/* The window to use: the one in front, else one that can be seen, else any of the app's. */
function rank(client) {
  return (client.focused ? 2 : 0) + (client.visibilityState === 'visible' ? 1 : 0);
}

/* How long a page gets to take a path. One that is only slow is steered as well, to the same place. */
const ANSWER_MS = 1000;

/*
 * Hands the path to the open page, which goes there as by a link of its own: it asks about changes that
 * are not saved before the address changes, and its history stays counted. False where nobody answers:
 * a page of an older version does not know the message.
 */
function handOver(win, path) {
  return new Promise((resolve) => {
    const { port1, port2 } = new MessageChannel();
    const settle = (taken) => {
      clearTimeout(timer);
      port1.close();
      resolve(taken);
    };
    const timer = setTimeout(() => settle(false), ANSWER_MS);
    port1.onmessage = () => settle(true);
    win.postMessage({ open: path }, [port2]);
  });
}

async function openAt(path) {
  const scope = self.registration.scope;
  const target = scope + path;
  const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
  const mine = windows
    .filter((client) => client.url.startsWith(scope))
    .sort((a, b) => rank(b) - rank(a))[0];
  if (!mine) {
    await self.clients.openWindow(target);
    return;
  }
  let win = mine;
  try {
    win = (await mine.focus()) || mine;
  } catch {
    // It stays where it is; the messages below still reach it.
  }
  // A notice with no place in it only brings the app to the front.
  if (path === '') return;
  if (await handOver(win, path)) return;
  try {
    await win.navigate(target);
  } catch {
    // A window this worker does not control cannot be steered: the app moves itself on this message.
    win.postMessage({ path });
  }
}
