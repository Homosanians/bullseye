import type { NoticeLevel, PushDevice } from '../../api/types';
import type { PushState } from '../../push/pushSetup';
import { formatClock, formatDateWords } from '../../time/boxTime';

/**
 * Where the docs explain push. The docs site's address is the one `docs/astro.config.mjs`
 * builds for; its Push notifications section.
 */
export const PUSH_DOCS_URL =
  'https://homosanians.github.io/bullseye/notifications/#push-notifications';

/**
 * The docs link to show, or null while the configured address is the placeholder (a `.invalid`
 * host), so nobody follows a dead link.
 */
export function docsLink(url: string = PUSH_DOCS_URL): string | null {
  try {
    return new URL(url).hostname.endsWith('.invalid') ? null : url;
  } catch {
    return null;
  }
}

/** Why push cannot work in this browser: a short line, then the details in an info callout. */
export interface PushReason {
  line: string;
  details: string[];
  /** The callout links to the docs' Push notifications. */
  docs: boolean;
}

/**
 * Every reason push can be unavailable (a short status, then an info callout with the details), each in the
 * same shape. `failed` may pass: it has a Try again.
 */
export const PUSH_REASONS: Readonly<Partial<Record<PushState, PushReason>>> = {
  plainHttp: {
    line: 'Push needs the secure address',
    details: [
      'You opened Bullseye over plain HTTP, and browsers allow push only over HTTPS.',
      "Open its https:// address, which may have another port. This device has to trust the server's certificate first.",
    ],
    docs: true,
  },
  insecure: {
    line: "Push isn't available in this browser",
    details: [
      "This browser doesn't trust the server's certificate.",
      "Open Bullseye by an address with a trusted certificate. On a phone, install the server's certificate from Settings › Network first.",
      "Private and incognito windows can't receive push.",
    ],
    docs: true,
  },
  iosNeedsInstall: {
    line: 'Push needs Bullseye on the Home Screen',
    details: [
      'On iPhone and iPad, only an app on the Home Screen gets push.',
      'Tap Share, then Add to Home Screen, and open Bullseye from there.',
    ],
    docs: true,
  },
  blocked: {
    line: 'Notifications are blocked for this site',
    details: [
      'This browser was told not to show notifications from Bullseye.',
      "Allow them in the browser's site settings, then come back to this page.",
    ],
    docs: false,
  },
  unsupported: {
    line: "This browser can't receive push",
    details: [
      'Use a current Chrome, Edge, Firefox or Safari for push.',
      'E-mail notices still reach you.',
    ],
    docs: false,
  },
  failed: {
    line: "Push couldn't be set up just now",
    details: ["The browser didn't answer in time. Try again in a moment."],
    docs: false,
  },
};

/** A day and a time, as the app writes them: `7 Nov 17:54`. */
export const formatDayTime = (at: string | number | Date) =>
  `${formatDateWords(at, { year: false })} ${formatClock(at)}`;

/** A device row's second line: `Added 31 Oct, last sent 7 Nov 17:54`. */
export function deviceFacts(device: PushDevice): string {
  const added = `Added ${formatDateWords(device.createdAt, { year: false })}`;
  return device.lastDeliveredAt === null
    ? `${added}, nothing sent yet`
    : `${added}, last sent ${formatDayTime(device.lastDeliveredAt)}`;
}

/** The level × channel grid's rows, in order, with their words. */
export const LEVEL_WORDS: readonly { level: NoticeLevel; label: string; info: string }[] = [
  { level: 'normal', label: 'Normal', info: 'Held back in quiet hours and while paused.' },
  {
    level: 'important',
    label: 'Important',
    info: 'Sent without a sound in quiet hours; held while paused.',
  },
  { level: 'critical', label: 'Critical', info: 'Always sent, in quiet hours and while paused.' },
];

/** The quiet hours a switch turns on with: every night from 22:00 to 07:00. */
export const NIGHTS: string[] = Array.from({ length: 7 }, () =>
  Array.from({ length: 24 }, (_, hour) => (hour >= 22 || hour < 7 ? '1' : '0')).join(''),
);

/** A quick pick of "Pause until": its words and the moment it ends, from `now`. */
export interface PauseChoice {
  value: string;
  label: string;
  until: (now: Date) => Date;
}

/** One hour, until 08:00 tomorrow (on this device's clock), one day, one week. */
export const PAUSE_CHOICES: readonly PauseChoice[] = [
  { value: 'hour', label: 'For 1 hour', until: (now) => new Date(now.getTime() + 3_600_000) },
  {
    value: 'morning',
    label: 'Until tomorrow 08:00',
    until: (now) => {
      const next = new Date(now);
      next.setDate(next.getDate() + 1);
      next.setHours(8, 0, 0, 0);
      return next;
    },
  },
  { value: 'day', label: 'For 24 hours', until: (now) => new Date(now.getTime() + 86_400_000) },
  { value: 'week', label: 'For 1 week', until: (now) => new Date(now.getTime() + 7 * 86_400_000) },
];
