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
  event.waitUntil(self.registration.showNotification(title, options));
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  const data = event.notification.data;
  const path = data && typeof data.path === 'string' ? data.path : '';
  event.waitUntil(openAt(self.registration.scope + path));
});

async function openAt(target) {
  const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
  const mine = windows.find((client) => client.url.startsWith(self.registration.scope));
  if (mine) {
    try {
      await mine.focus();
      await mine.navigate(target);
      return;
    } catch {
      // A window this worker cannot steer: open one instead.
    }
  }
  await self.clients.openWindow(target);
}
