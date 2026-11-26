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

/** The version an admin hid the notice for, in this browser, under that admin's user id. */
const dismissedKey = (userId: string) => `bullseye.updateNotice.dismissed.${userId}`;
/** The failed update attempt an admin hid the notice for, in this browser, under that admin's user id. */
const failedDismissedKey = (userId: string) => `bullseye.updateNotice.failedDismissed.${userId}`;

/** Hides kept in this page too: without storage the notice stays hidden until the page is loaded again. */
const hiddenHere = new Map<string, string>();

function readStored(key: string): string | null {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return hiddenHere.get(key) ?? null;
  }
}

function writeStored(key: string, value: string): void {
  try {
    window.localStorage.setItem(key, value);
  } catch {
    hiddenHere.set(key, value);
  }
}

/**
 * One failed attempt, so the next attempt that fails is said again. `GET updates` carries no id for
 * an attempt and each of its fields may be null, so the attempt is all of them together: two
 * failures alike in every one (versions, reason and end time) are the same report read twice.
 */
const attemptOf = (result: NonNullable<Updates['lastResult']>) =>
  JSON.stringify([result.from, result.to, result.error, result.at]);

/**
 * A newer release is out (patterns/system.md, Updates; spec D2-a): "Bullseye 0.2.0 is available."
 * with its release notes on GitHub and Details (Settings, System), in the shell's one strip
 * (`ShellStrip`). Admins only: anyone else never asks `GET updates`, and sees nothing. Hidden per
 * version, for that admin in this browser, so the next release shows again. Nothing while the connection has the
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
  const { isAdmin, me } = usePermissions();
  const userId = me?.id ?? '';
  const { reachable, updated } = useConnectionState();
  const phoneWindow = useMediaQuery(PHONE_QUERY);
  const phone = phoneShown ?? phoneWindow;
  const [read, setRead] = useState<Updates | null>(null);
  // Each hide is kept under the admin who hid it; a hide draws the notice again from storage.
  const [, setHidden] = useState(0);
  const dismissed = readStored(dismissedKey(userId));
  const failedDismissed = readStored(failedDismissedKey(userId));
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
            writeStored(failedDismissedKey(userId), attemptOf(result));
            setHidden((count) => count + 1);
          }}
        >
          <Icon icon={X} size="sm" />
        </Button>
      </ShellStrip>
    );
  }

  const offered = updates.available;
  // With automatic updates off (updates.auto), a newer release is not said here; a failed update, above, still is.
  if (offered === null || updates.auto === 'off' || dismissed === offered.version) return null;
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
          writeStored(dismissedKey(userId), offered.version);
          setHidden((count) => count + 1);
        }}
      >
        <Icon icon={X} size="sm" />
      </Button>
    </ShellStrip>
  );
}
