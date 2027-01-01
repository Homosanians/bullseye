import { ApiError, type ApiClient } from '../api/client';
import type { PushDevice } from '../api/types';
import { navigate } from '../navigation';

/**
 * Whether this browser can get push from the box, in the words the Notifications page explains:
 * `plainHttp` (the page was opened over plain HTTP, where a browser gives no service worker),
 * `insecure` (its certificate is not trusted, so no service worker), `iosNeedsInstall`
 * (iPhone and iPad give push to a Home Screen app only), `blocked` (the person refused it in the
 * browser), `failed` (the worker could not be set up just now: worth trying again), `unsupported`, and `off` or `on` for a browser that can.
 */
export type PushState =
  | 'unsupported'
  | 'plainHttp'
  | 'insecure'
  | 'iosNeedsInstall'
  | 'blocked'
  | 'failed'
  | 'off'
  | 'on';

/** The worker is beside the page, so it works under any base path a reverse proxy gives the box. */
const workerUrl = () => new URL('sw.js', document.baseURI).href;

/** Which stored device is this browser: the box does not give the endpoint back. */
const DEVICE_KEY = 'bullseye.push.device';

export function thisDeviceId(): string | null {
  try {
    return window.localStorage.getItem(DEVICE_KEY);
  } catch {
    return null;
  }
}

function rememberDevice(id: string | null) {
  try {
    if (id === null) window.localStorage.removeItem(DEVICE_KEY);
    else window.localStorage.setItem(DEVICE_KEY, id);
  } catch {
    // Private browsing: the page then offers to turn push on again, which is harmless.
  }
}

function isApple(): boolean {
  const agent = navigator.userAgent;
  // An iPad asks for the desktop site and says Macintosh; it is the touch screen that gives it away.
  return (
    /iPhone|iPad|iPod/.test(agent) || (/Macintosh/.test(agent) && navigator.maxTouchPoints > 1)
  );
}

const isSecurityError = (error: unknown) =>
  error instanceof DOMException ? error.name === 'SecurityError' : false;

function canPush(): boolean {
  return 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;
}

export async function pushState(): Promise<PushState> {
  if (!window.isSecureContext) {
    return new URL(document.baseURI).protocol === 'http:' ? 'plainHttp' : 'insecure';
  }
  if (!canPush()) {
    const standalone = (navigator as Navigator & { standalone?: boolean }).standalone === true;
    return isApple() && !standalone ? 'iosNeedsInstall' : 'unsupported';
  }
  if (Notification.permission === 'denied') return 'blocked';
  try {
    // Registering is how the browser says whether it trusts the page: a certificate it does not
    // trust is a SecurityError here, and nothing else tells the page.
    const registration = await navigator.serviceWorker.register(workerUrl());
    const subscription = await registration.pushManager.getSubscription();
    return subscription === null ? 'off' : 'on';
  } catch (error) {
    // Any other failure may pass (a busy browser, a flaky start): it is not "cannot".
    return isSecurityError(error) ? 'insecure' : 'failed';
  }
}

/** A key the box gives as base64url, as the bytes `subscribe` wants. */
function keyBytes(key: string): Uint8Array<ArrayBuffer> {
  const padded = key
    .replaceAll('-', '+')
    .replaceAll('_', '/')
    .padEnd(Math.ceil(key.length / 4) * 4, '=');
  const text = atob(padded);
  const bytes = new Uint8Array(text.length);
  for (let at = 0; at < text.length; at++) bytes[at] = text.charCodeAt(at);
  return bytes;
}

/**
 * Asks for the permission, registers the worker, subscribes with the box's key and tells the box.
 * It throws when the person says no, or when the box refuses the subscription (the browser's is
 * then dropped, so no half-made subscription is left behind).
 */
export async function turnOnPush(api: ApiClient, label: string): Promise<PushDevice> {
  const permission = await Notification.requestPermission();
  if (permission !== 'granted') throw new Error('Notifications are not allowed for this site.');
  const key = await api.getPushKey();
  await navigator.serviceWorker.register(workerUrl());
  const registration = await navigator.serviceWorker.ready;
  const options = { userVisibleOnly: true, applicationServerKey: keyBytes(key) };
  let subscription: PushSubscription;
  try {
    subscription = await registration.pushManager.subscribe(options);
  } catch (error) {
    // The box's key changed since this browser subscribed: the old subscription is for the old
    // key and the browser refuses a new one beside it. Drop it and subscribe once more.
    if (!(error instanceof DOMException) || error.name !== 'InvalidStateError') throw error;
    await (await registration.pushManager.getSubscription())?.unsubscribe();
    subscription = await registration.pushManager.subscribe(options);
  }
  const { endpoint, keys } = subscription.toJSON();
  try {
    if (!endpoint || !keys?.p256dh || !keys.auth)
      throw new Error('The browser gave no push address.');
    const device = await api.addPushDevice({
      endpoint,
      keys: { p256dh: keys.p256dh, auth: keys.auth },
      label,
    });
    rememberDevice(device.id);
    return device;
  } catch (error) {
    await subscription.unsubscribe();
    throw error;
  }
}

/** Stops this browser's push and removes the device from the box. */
export async function turnOffPush(api: ApiClient, device: PushDevice): Promise<void> {
  const registration = await navigator.serviceWorker.getRegistration(workerUrl());
  const subscription = await registration?.pushManager.getSubscription();
  await subscription?.unsubscribe();
  await removeDevice(api, device.id);
  rememberDevice(null);
}

/** "Chrome on Android", "Safari on iPhone": the name of a device in the list, from its browser. */
export function deviceLabel(userAgent: string): string {
  const system = /iPhone/.test(userAgent)
    ? 'iPhone'
    : /iPad/.test(userAgent)
      ? 'iPad'
      : /Android/.test(userAgent)
        ? 'Android'
        : /Windows/.test(userAgent)
          ? 'Windows'
          : /Mac OS X|Macintosh/.test(userAgent)
            ? 'Mac'
            : /CrOS/.test(userAgent)
              ? 'ChromeOS'
              : /Linux/.test(userAgent)
                ? 'Linux'
                : null;
  // The order matters: Edge and Samsung Internet say Chrome, Chrome says Safari.
  const browser = /EdgA?\/|Edg\//.test(userAgent)
    ? 'Edge'
    : /SamsungBrowser/.test(userAgent)
      ? 'Samsung Internet'
      : /OPR\/|Opera/.test(userAgent)
        ? 'Opera'
        : /Firefox\/|FxiOS/.test(userAgent)
          ? 'Firefox'
          : /Chrome\/|CriOS/.test(userAgent)
            ? 'Chrome'
            : /Safari\//.test(userAgent)
              ? 'Safari'
              : null;
  if (browser && system) return `${browser} on ${system}`;
  return browser ?? system ?? 'This device';
}

/**
 * A press on a notification hands its place to the page that is open (`open`), which says that it takes
 * it and goes there as by a link: the worker would steer the window past the guard on unsaved changes.
 * `path` is what a worker sends that could not steer the window. Only an address inside the app is taken.
 */
export function listenForNotificationClicks(): void {
  if (!('serviceWorker' in navigator)) return;
  navigator.serviceWorker.addEventListener('message', (event: MessageEvent<unknown>) => {
    const data = event.data as { open?: unknown; path?: unknown } | null;
    const path = data?.open ?? data?.path;
    if (typeof path !== 'string' || !path.startsWith('#/')) return;
    // Taken: the worker then leaves the window alone, whatever the person answers here.
    event.ports[0]?.postMessage(true);
    navigate(path);
  });
}

/**
 * Removes a device from the box. A device the box has already removed (it prunes one that the push service keeps
 * refusing) answers 404, and is gone all the same.
 */
export async function removeDevice(api: ApiClient, deviceId: string): Promise<void> {
  try {
    await api.removePushDevice(deviceId);
  } catch (failure) {
    if (!(failure instanceof ApiError && failure.status === 404)) throw failure;
  }
}
