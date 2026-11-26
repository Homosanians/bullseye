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

function readDismissed(): string | null {
  try {
    return window.localStorage.getItem(DISMISSED_KEY);
  } catch {
    return null;
  }
}

function writeDismissed(version: string): void {
  try {
    window.localStorage.setItem(DISMISSED_KEY, version);
  } catch {
    // Without storage the notice is hidden until the page is loaded again.
  }
}

/**
 * A newer release is out (patterns/system.md, Updates; spec D2-a): "Bullseye 0.2.0 is available."
 * with its release notes on GitHub and Details (Settings, System), in the shell's one strip
 * (`ShellStrip`). Admins only: anyone else never asks `GET updates`, and sees nothing. Hidden per
 * version in this browser, so the next release shows again. Nothing while the connection has the
 * strip (`ConnectionBar` comes first), while an update runs, on a development build, or when the
 * last check failed and offers nothing: a failed check is said on the Updates card only.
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
  const [dismissed, setDismissed] = useState(readDismissed);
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
  const offered = updates?.available ?? null;
  if (!specimen && (!isAdmin || !reachable || updated)) return null;
  if (updates === null || offered === null || updates.note !== null) return null;
  if (updates.updater === 'busy' || dismissed === offered.version) return null;

  const dismiss = t('updateNotice.dismiss');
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
      <span className={shellStripAction}>
        <a href={`${areaHref('settings')}/system`}>{t('updateNotice.details')}</a>
      </span>
      <Button
        variant="text"
        icon
        className={shellStripAction}
        aria-label={dismiss}
        title={dismiss}
        onClick={() => {
          writeDismissed(offered.version);
          setDismissed(offered.version);
        }}
      >
        <Icon icon={X} size="sm" />
      </Button>
    </ShellStrip>
  );
}
