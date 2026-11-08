import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { useContext } from 'react';
import i18next from 'i18next';
import ICU from 'i18next-icu';
import { initReactI18next } from 'react-i18next';
import { afterEach, vi } from 'vitest';
import { english } from '../i18n/generated/english';
import { SHARED_OPTIONS } from '../i18n/startI18n';
import { forgetRecordedChoices } from '../screens/recordedQuality';

// The UI text in English, at once: a screen rendered alone reads its words as the app shows them,
// with no server to load the catalogs from and no wait. `npm run i18n:sync` keeps `english` current.
await i18next
  .use(ICU)
  .use(initReactI18next)
  .init({
    ...SHARED_OPTIONS,
    lng: 'en',
    resources: { en: english },
    initAsync: false,
    react: { useSuspense: false },
  });

// A screen rendered alone in a test has no shell to say who is signed in. The real hook fails closed;
// here a screen with no provider above it sees an administrator, so the older tests need no wrapper.
// A test that wants another user (or none) provides it, and `permissions.test.tsx` tests the real hook.
vi.mock('../api/permissions', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../api/permissions')>();
  const { PERMISSIONS } = await import('../api/types');
  const ADMIN_ME = { isAdmin: true, permissions: [...PERMISSIONS] } as import('../api/types').Me;
  return {
    ...actual,
    usePermissions: () => {
      const provided = useContext(actual.MeContext);
      const me = provided === undefined ? ADMIN_ME : provided;
      return {
        me,
        has: (permission: Parameters<typeof actual.hasPermission>[1]) =>
          actual.hasPermission(me, permission),
        isAdmin: me?.isAdmin ?? false,
      };
    },
  };
});

afterEach(() => {
  cleanup();
  // The LQ/HQ choice for recordings is kept for the page's life: each test starts with none.
  forgetRecordedChoices();
  // What a screen keeps for the tab (a camera's PTZ capabilities, `ptz/capsCache`) is one test's: the next starts with none.
  window.sessionStorage.clear();
});

// A second, the library's default, is not enough for a screen to appear on a machine that is
// busy with other work (the slow CI runner needed more than 5 s for a screen). A passing test
// does not wait any longer for this.
configure({ asyncUtilTimeout: 15_000 });

// jsdom has no media stack. These stand-ins let components with a <video> mount; nothing plays.
// (jsdom's own load, play and pause only log "not implemented", and the object addresses of this
// environment take blobs only, where a browser also takes a media source.)
URL.createObjectURL = () => 'blob:test';
URL.revokeObjectURL = () => undefined;
HTMLMediaElement.prototype.load = () => undefined;
HTMLMediaElement.prototype.play = () => Promise.resolve();
HTMLMediaElement.prototype.pause = () => undefined;
