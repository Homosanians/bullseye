import type { UpdateOffer, Updates } from './types';

/**
 * How the demo box's updates start (`?updates=<state>`, release plumbing Task 9), so each state of
 * Settings › System › Updates and the shell's notice can be seen in the browser:
 * - `uptodate`: checked, nothing newer;
 * - `available`: 0.2.0, Update now (the updater is there);
 * - `manual`: 0.2.0 without the updater, by hand; `breaking`: a breaking 0.3.0, by hand;
 * - `busy`: the updater is backing up for 0.2.0;
 * - `updated`, `rolled-back`, `interrupted`, `failed`, `refused`: how the last update ended;
 * - `check-failed`: the last check could not reach GitHub; `off`: the version check is off;
 * - `automatic`: the last update, asked for by automatic updates, was rolled back;
 * - `dev`: a development build, never offered a release.
 * Without it the demo has not checked yet and offers nothing, as a new server does.
 */
export const UPDATES_DEMO_STATES = [
  'uptodate',
  'available',
  'manual',
  'breaking',
  'busy',
  'updated',
  'rolled-back',
  'interrupted',
  'failed',
  'refused',
  'check-failed',
  'off',
  'automatic',
  'dev',
] as const;
export type UpdatesDemoState = (typeof UPDATES_DEMO_STATES)[number];

export function isUpdatesDemoState(value: string | null): value is UpdatesDemoState {
  return value !== null && (UPDATES_DEMO_STATES as readonly string[]).includes(value);
}

const NOTES = (version: string) =>
  `https://github.com/Homosanians/bullseye/releases/tag/v${version}`;

const STEPS = (version: string) =>
  `# In .env, beside docker-compose.yml:\nBULLSEYE_VERSION=${version}\n# Then, in that folder:\ndocker compose pull\ndocker compose up --detach`;

const offer = (version: string, more: Partial<UpdateOffer> = {}): UpdateOffer => ({
  version,
  notes: NOTES(version),
  breaking: false,
  oneClick: true,
  manualReason: null,
  published: '2026-11-20T12:00:00Z',
  ...more,
});

/** The demo's `GET updates` before any request, in a state; `at` is a moment an hour before the demo's clock. */
export function seedUpdates(
  state: UpdatesDemoState | null,
  at: (offsetMs: number) => string,
): Updates {
  const checked: Updates = {
    running: '0.1.0+3f9c2ab',
    note: null,
    channel: 'stable',
    check: true,
    lastCheck: at(-3_600_000),
    lastCheckResult: 'ok',
    available: null,
    updater: 'idle',
    updaterStep: null,
    lastResult: null,
    manualSteps: null,
    lastAutomatic: null,
    auto: 'notify',
  };
  const offered = { ...checked, available: offer('0.2.0'), manualSteps: STEPS('0.2.0') };
  const ended = (
    result: NonNullable<Updates['lastResult']>['state'],
    error: string | null,
    automatic = false,
  ) => ({
    state: result,
    from: '0.1.0',
    to: '0.2.0',
    error,
    at: at(-1_800_000),
    automatic,
  });
  switch (state) {
    case null:
      return { ...checked, lastCheck: null, lastCheckResult: null };
    case 'uptodate':
      return checked;
    case 'available':
      return offered;
    case 'manual':
      return {
        ...offered,
        updater: 'absent',
        available: offer('0.2.0', { oneClick: false, manualReason: 'updater-absent' }),
      };
    case 'breaking':
      return {
        ...checked,
        available: offer('0.3.0', { breaking: true, oneClick: false, manualReason: 'breaking' }),
        manualSteps: `Bullseye 0.3.0 changes the compose file or .env. Follow the Upgrade notes in its release notes: ${NOTES('0.3.0')}`,
      };
    case 'busy':
      return { ...offered, updater: 'busy', updaterStep: 'backing-up' };
    case 'updated':
      return {
        ...checked,
        running: '0.2.0+9d1e4f7',
        lastResult: ended('updated', null),
      };
    case 'rolled-back':
      return {
        ...offered,
        lastResult: ended('rolled-back', 'Camera Gate did not record again within 300 seconds.'),
      };
    case 'interrupted':
      return {
        ...offered,
        lastResult: ended('interrupted', 'The updater was restarted during the backup.'),
      };
    case 'failed':
      return {
        ...offered,
        updater: 'failed',
        lastResult: ended(
          'failed',
          'Bullseye 0.1.0 did not record again after going back within 300 seconds.',
        ),
      };
    case 'refused':
      return {
        ...offered,
        lastResult: ended(
          'refused',
          'The data volume has less free space than twice the backup needs.',
        ),
      };
    case 'automatic':
      return {
        ...offered,
        lastResult: ended(
          'rolled-back',
          'Camera Gate did not record again within 300 seconds.',
          true,
        ),
        lastAutomatic: ended('rolled-back', null, true),
      };
    case 'check-failed':
      return { ...checked, lastCheckResult: 'failed' };
    case 'off':
      return { ...checked, check: false, lastCheck: null, lastCheckResult: null };
    case 'dev':
      return {
        ...checked,
        running: '0.0.0-dev+unknown',
        note: 'development build: updates come from its own deploy',
        lastCheck: null,
        lastCheckResult: null,
      };
  }
}
