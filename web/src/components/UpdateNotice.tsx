import { X } from 'lucide-react';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useConnectionState } from '../api/connection';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { Updates } from '../api/types';
import { onUpdates } from '../api/updatesFeed';
import { areaHref } from '../screens/areas';
import { Button } from './Button';
import { Icon } from './Icon';
import { ShellStrip, shellStripAction, shellStripText } from './ShellStrip';
import { PHONE_QUERY, useMediaQuery } from './useMediaQuery';

/** How often the shell reads `GET updates` again: the server itself checks about once a day. */
const READ_EVERY_MS = 3_600_000;

/** The version an admin hid the notice for, in this browser. */
const DISMISSED_KEY = 'bullseye.updateNotice.dismissed';
/** The failed update attempt (its version and when it ended) an admin hid the notice for, in this browser. */
const FAILED_DISMISSED_KEY = 'bullseye.updateNotice.failedDismissed';

function readStored(key: string): string | null {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return null;
  }
}

function writeStored(key: string, value: string): void {
  try {
    window.localStorage.setItem(key, value);
  } catch {
    // Without storage the notice is hidden until the page is loaded again.
  }
}

/** One failed attempt: its version and when it ended, so the next attempt that fails is said again. */
const attemptOf = (result: NonNullable<Updates['lastResult']>) =>
  `${result.to ?? ''}@${result.at ?? ''}`;

/**
 * A newer release is out (patterns/system.md, Updates; spec D2-a): "Bullseye 0.2.0 is available."
 * with its release notes on GitHub and Details (Settings, System), in the shell's one strip
 * (`ShellStrip`). Admins only: anyone else never asks `GET updates`, and sees nothing. Hidden per
 * version in this browser, so the next release shows again. Nothing while the connection has the
 * strip (`ConnectionBar` comes first), while an update runs, on a development build, or when the
 * last check failed and offers nothing: a failed check is said on the Updates card only.
 * An update that failed, going back included (spec D2-b, step 10.6), comes first: "The update to
 * Bullseye 0.2.0 failed." with Details, hidden per attempt.
 */
export function UpdateNotice({
  placement = 'page',
  phone: phoneShown,
  updates: given,
}: {
  /** The shell's row under the top bar (the app); `inline` on its own (the design system page). */
  placement?: 'page' | 'inline';
  /** Draw it as on a phone whatever the window (the design system page's phone specimen). */
  phone?: boolean;
  /** The design system page's specimen: this answer, never asked for. */
  updates?: Updates;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { isAdmin } = usePermissions();
  const { reachable, updated } = useConnectionState();
  const phoneWindow = useMediaQuery(PHONE_QUERY);
  const phone = phoneShown ?? phoneWindow;
  const [read, setRead] = useState<Updates | null>(null);
  const [dismissed, setDismissed] = useState(() => readStored(DISMISSED_KEY));
  const [failedDismissed, setFailedDismissed] = useState(() => readStored(FAILED_DISMISSED_KEY));
  const specimen = given !== undefined;

  useEffect(() => {
    if (!isAdmin || specimen) return;
    let live = true;
    const ask = () => {
      api.getUpdates().then(
        (answer) => {
          if (live) setRead(answer);
        },
        // A failed read keeps what was read: the strip is no place for an error.
        () => undefined,
      );
    };
    ask();
    const timer = setInterval(ask, READ_EVERY_MS);
    const stop = onUpdates((answer) => {
      setRead(answer);
    });
    return () => {
      live = false;
      clearInterval(timer);
      stop();
    };
  }, [api, isAdmin, specimen]);

  const updates = given ?? read;
  if (!specimen && (!isAdmin || !reachable || updated)) return null;
  if (updates === null || updates.note !== null || updates.updater === 'busy') return null;
  const dismiss = t('updateNotice.dismiss');
  const details = (
    <span className={shellStripAction}>
      <a href={`${areaHref('settings')}/system`}>{t('updateNotice.details')}</a>
    </span>
  );

  const result = updates.lastResult;
  if (result?.state === 'failed' && attemptOf(result) !== failedDismissed) {
    const version = result.to ?? t('updates.theNewRelease');
    const hide = t('updateNotice.dismissFailed');
    return (
      <ShellStrip placement={placement} testId="update-notice">
        <span className={shellStripText}>
          {phone
            ? t('updateNotice.failedShort', { version })
            : t('updateNotice.failed', { version })}
        </span>
        {details}
        <Button
          variant="text"
          icon
          className={shellStripAction}
          aria-label={hide}
          title={hide}
          onClick={() => {
            writeStored(FAILED_DISMISSED_KEY, attemptOf(result));
            setFailedDismissed(attemptOf(result));
          }}
        >
          <Icon icon={X} size="sm" />
        </Button>
      </ShellStrip>
    );
  }

  const offered = updates.available;
  if (offered === null || dismissed === offered.version) return null;
  return (
    <ShellStrip placement={placement} testId="update-notice">
      <span className={shellStripText}>
        {phone
          ? t('updateNotice.availableShort', { version: offered.version })
          : t('updateNotice.available', { version: offered.version })}
      </span>
      <span className={shellStripAction}>
        <a href={offered.notes} target="_blank" rel="noreferrer">
          {t('updates.releaseNotes')}
        </a>
      </span>
      {details}
      <Button
        variant="text"
        icon
        className={shellStripAction}
        aria-label={dismiss}
        title={dismiss}
        onClick={() => {
          writeStored(DISMISSED_KEY, offered.version);
          setDismissed(offered.version);
        }}
      >
        <Icon icon={X} size="sm" />
      </Button>
    </ShellStrip>
  );
}
