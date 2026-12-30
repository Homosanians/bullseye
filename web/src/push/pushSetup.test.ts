import { afterEach, expect, test, vi, type Mock } from 'vitest';
import { ApiError, type ApiClient } from '../api/client';
import type { PushDevice } from '../api/types';
import { deviceLabel, pushState, removeDevice, turnOffPush, turnOnPush } from './pushSetup';

/*
 * jsdom has no service workers and no push. Each test builds the browser it needs from stand-ins
 * and takes them away afterwards.
 */

const restores: (() => void)[] = [];

function stub(target: object, key: string, value: unknown) {
  const had = Object.getOwnPropertyDescriptor(target, key);
  Object.defineProperty(target, key, { value, configurable: true, writable: true });
  restores.push(() => {
    if (had) Object.defineProperty(target, key, had);
    else Reflect.deleteProperty(target, key);
  });
}

afterEach(() => {
  while (restores.length > 0) restores.pop()?.();
  window.localStorage.clear();
});

const CHROME_ANDROID =
  'Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36';
const SAFARI_IPHONE =
  'Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1';

interface FakeSubscription {
  endpoint: string;
  toJSON: () => { endpoint: string; keys: { p256dh: string; auth: string } };
  unsubscribe: Mock<() => Promise<boolean>>;
}

function subscription(): FakeSubscription {
  return {
    endpoint: 'https://push.example/abc',
    toJSON: () => ({
      endpoint: 'https://push.example/abc',
      keys: { p256dh: 'p256dh-key', auth: 'auth-secret' },
    }),
    unsubscribe: vi.fn(() => Promise.resolve(true)),
  };
}

/** A browser that can push: secure, with a worker that registers, a permission and a push manager. */
function pushBrowser({
  permission = 'default',
  existing = null,
  register = vi.fn<(url: string) => Promise<void>>(() => Promise.resolve()),
  userAgent = CHROME_ANDROID,
}: {
  permission?: NotificationPermission;
  existing?: FakeSubscription | null;
  register?: Mock<(url: string) => Promise<void>>;
  userAgent?: string;
} = {}) {
  const made = subscription();
  const subscribe = vi.fn<(options: unknown) => Promise<FakeSubscription>>(() =>
    Promise.resolve(made),
  );
  const registration = {
    pushManager: { getSubscription: () => Promise.resolve(existing), subscribe },
  };
  stub(window, 'isSecureContext', true);
  stub(navigator, 'userAgent', userAgent);
  stub(navigator, 'serviceWorker', {
    register: (url: string) => register(url).then(() => registration),
    ready: Promise.resolve(registration),
    getRegistration: () => Promise.resolve(registration),
  });
  stub(window, 'PushManager', vi.fn());
  stub(window, 'Notification', {
    permission,
    requestPermission: vi.fn(() => Promise.resolve('granted' as NotificationPermission)),
  });
  return { register, subscribe, made };
}

test('the push state is insecure when service worker registration is refused for the certificate', async () => {
  pushBrowser({
    register: vi.fn(() =>
      Promise.reject(new DOMException('An SSL certificate error occurred', 'SecurityError')),
    ),
  });

  expect(await pushState()).toBe('insecure');
});

test('an iPhone outside the home screen is told to add Bullseye there', async () => {
  stub(window, 'isSecureContext', true);
  stub(navigator, 'userAgent', SAFARI_IPHONE);
  stub(navigator, 'serviceWorker', { register: () => Promise.resolve({}) });
  stub(navigator, 'standalone', false);
  // Safari on iOS has no PushManager until the app is on the Home Screen.
  Reflect.deleteProperty(window, 'PushManager');

  expect(await pushState()).toBe('iosNeedsInstall');
});

test('a blocked permission is blocked, and a subscription decides between on and off', async () => {
  pushBrowser({ permission: 'denied' });
  expect(await pushState()).toBe('blocked');

  pushBrowser({ existing: null });
  expect(await pushState()).toBe('off');

  pushBrowser({ existing: subscription() });
  expect(await pushState()).toBe('on');
});

test('the worker is registered beside the page, so a base path is kept', async () => {
  const { register } = pushBrowser();

  await pushState();

  expect(register).toHaveBeenCalledTimes(1);
  expect(new URL(register.mock.calls[0]?.[0] ?? '').pathname).toMatch(/\/sw\.js$/);
});

test('turning push on registers the worker, subscribes with the box key and stores the device', async () => {
  const { register, subscribe } = pushBrowser();
  const stored: PushDevice = {
    id: 'push-1',
    label: 'Chrome on Android',
    createdAt: '2026-10-22T08:00:00Z',
    lastDeliveredAt: null,
    failing: false,
  };
  const addPushDevice = vi.fn<(request: unknown) => Promise<PushDevice>>(() =>
    Promise.resolve(stored),
  );
  const api = {
    // 65 bytes starting with 4, as a P-256 point does.
    getPushKey: vi.fn(() =>
      Promise.resolve(Buffer.from([4, ...new Array<number>(64).fill(7)]).toString('base64url')),
    ),
    addPushDevice,
  } as unknown as ApiClient;

  const device = await turnOnPush(api, 'Chrome on Android');

  expect(device).toBe(stored);
  expect(register).toHaveBeenCalledTimes(1);
  const options = subscribe.mock.calls[0]?.[0] as {
    userVisibleOnly: boolean;
    applicationServerKey: Uint8Array;
  };
  expect(options.userVisibleOnly).toBe(true);
  expect(options.applicationServerKey[0]).toBe(4);
  expect(options.applicationServerKey.length).toBe(65);
  expect(addPushDevice).toHaveBeenCalledWith({
    endpoint: 'https://push.example/abc',
    keys: { p256dh: 'p256dh-key', auth: 'auth-secret' },
    label: 'Chrome on Android',
  });
  expect(window.localStorage.getItem('bullseye.push.device')).toBe('push-1');
});

test('a worker that fails to register for another reason is a failure to try again, not unsupported', async () => {
  pushBrowser({ register: vi.fn(() => Promise.reject(new Error('the browser was busy'))) });

  expect(await pushState()).toBe('failed');
});

test('a key the box changed drops the old subscription and subscribes once more', async () => {
  const old = subscription();
  const { subscribe, made } = pushBrowser({ existing: old });
  subscribe.mockRejectedValueOnce(new DOMException('different key', 'InvalidStateError'));
  const addPushDevice = vi.fn<(request: unknown) => Promise<PushDevice>>(() =>
    Promise.resolve({
      id: 'push-2',
      label: 'x',
      createdAt: '2026-10-22T08:00:00Z',
      lastDeliveredAt: null,
      failing: false,
    }),
  );
  const api = { getPushKey: () => Promise.resolve('BAQE'), addPushDevice } as unknown as ApiClient;

  await turnOnPush(api, 'x');

  expect(old.unsubscribe).toHaveBeenCalledTimes(1);
  expect(subscribe).toHaveBeenCalledTimes(2);
  expect(made.unsubscribe).not.toHaveBeenCalled();
  expect(addPushDevice).toHaveBeenCalledTimes(1);
});

test('a subscription the box refuses is dropped in the browser too', async () => {
  const { made } = pushBrowser();
  const api = {
    getPushKey: () => Promise.resolve('BAQE'),
    addPushDevice: () => Promise.reject(new Error('refused')),
  } as unknown as ApiClient;

  await expect(turnOnPush(api, 'x')).rejects.toThrow('refused');

  expect(made.unsubscribe).toHaveBeenCalled();
});

test('turning push off unsubscribes the browser and removes the device from the box', async () => {
  const existing = subscription();
  pushBrowser({ existing });
  window.localStorage.setItem('bullseye.push.device', 'push-1');
  const removePushDevice = vi.fn<(id: string) => Promise<void>>(() => Promise.resolve());
  const api = { removePushDevice } as unknown as ApiClient;

  await turnOffPush(api, {
    id: 'push-1',
    label: 'x',
    createdAt: '2026-10-22T08:00:00Z',
    lastDeliveredAt: null,
    failing: false,
  });

  expect(existing.unsubscribe).toHaveBeenCalled();
  expect(removePushDevice).toHaveBeenCalledWith('push-1');
  expect(window.localStorage.getItem('bullseye.push.device')).toBeNull();
});

test('a device is named from its browser and its system', () => {
  expect(deviceLabel(CHROME_ANDROID)).toBe('Chrome on Android');
  expect(deviceLabel(SAFARI_IPHONE)).toBe('Safari on iPhone');
  expect(
    deviceLabel(
      'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Edg/130.0.0.0',
    ),
  ).toBe('Edge on Windows');
  expect(
    deviceLabel('Mozilla/5.0 (X11; Linux x86_64; rv:131.0) Gecko/20100101 Firefox/131.0'),
  ).toBe('Firefox on Linux');
  expect(deviceLabel('')).toBe('This device');
});

test('removing a device the box has already removed is not an error', async () => {
  const gone = new ApiError({ type: 'about:blank', title: 'Not found', status: 404 });
  const api = { removePushDevice: () => Promise.reject(gone) } as unknown as ApiClient;

  await expect(removeDevice(api, 'push-1')).resolves.toBeUndefined();
});

test('any other failure to remove a device is still told', async () => {
  const refused = new ApiError({ type: 'about:blank', title: 'Forbidden', status: 403 });
  const api = { removePushDevice: () => Promise.reject(refused) } as unknown as ApiClient;

  await expect(removeDevice(api, 'push-1')).rejects.toBe(refused);
});

test('a page opened over plain HTTP says so, and does not blame the certificate', async () => {
  pushBrowser();
  stub(window, 'isSecureContext', false);
  stub(document, 'baseURI', 'http://nvr.example/');
  expect(await pushState()).toBe('plainHttp');

  stub(document, 'baseURI', 'https://nvr.example/');
  expect(await pushState()).toBe('insecure');
});
