import { useContext, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ConnectionContext, useConnectionState } from '../api/connection';
import { Button } from './Button';
import { cx } from './cx';
import { PHONE_QUERY, useMediaQuery } from './useMediaQuery';
import styles from './ConnectionBar.module.css';

/** How long "Connected to Bullseye again." stays in the live region after it was said. */
const BACK_SAID_MS = 10_000;

/**
 * One place says the connection is lost (patterns/feedback.md, Connection). While Bullseye cannot
 * be reached, the top bar's health says "Reconnecting" from 600 px up; on a phone its words give
 * way to an icon, so there this calm strip under the top bar says it instead: a spinner and
 * "Reconnecting to Bullseye…", in muted colours. Both follow PHONE_QUERY, so at every width exactly
 * one of them shows. After Bullseye came back running another version, "Bullseye was updated."
 * with a Reload button, at every width (the top bar does not say that); on a phone the short
 * "Bullseye updated", so it stays one line. It never reloads by itself: the user may be typing.
 * The strip is a row of the shell's own, so the screen starts under it: it never covers the page,
 * live video least of all. Nothing while all is well. It is no live region: the shell's
 * ConnectionAnnouncer says each change once.
 */
export function ConnectionBar({
  placement = 'page',
  phone: phoneShown,
}: {
  /** The shell's row under the top bar (the app); `inline` on its own (the design system page). */
  placement?: 'page' | 'inline';
  /** Draw it as on a phone whatever the window (the design system page's phone specimen). */
  phone?: boolean;
}) {
  const { t } = useTranslation('core');
  const connection = useContext(ConnectionContext);
  const { reachable, updated } = useConnectionState();
  const phoneWindow = useMediaQuery(PHONE_QUERY);
  const phone = phoneShown ?? phoneWindow;
  if (reachable && !updated) return null;
  // From 600 px up the top bar's health already says "Reconnecting": a pill would say it twice.
  if (!reachable && !phone && placement === 'page') return null;
  return (
    <div
      className={cx(styles.bar, placement === 'inline' && styles.inline)}
      data-testid="connection-bar"
      // The shell's strip moves --shell-top down by its height (ConnectionBar.module.css).
      data-shell-notice={placement === 'page' ? '' : undefined}
    >
      {!reachable ? (
        <>
          <span className={styles.spinner} aria-hidden="true" />
          <span className={styles.text}>{t('connection.reconnecting')}</span>
        </>
      ) : (
        <>
          <span className={styles.text}>
            {phone ? t('connection.updatedShort') : t('connection.updated')}
          </span>
          <Button variant="link" className={styles.action} onClick={() => connection?.reload()}>
            {t('connection.reload')}
          </Button>
        </>
      )}
    </div>
  );
}

/**
 * The connection's one live region, mounted once in the shell and never visible: it says losing
 * Bullseye, getting it back and an update, once each, whichever of the pill or the top bar shows
 * it. Empty at startup, so nothing is said while all is well.
 */
export function ConnectionAnnouncer() {
  const { t } = useTranslation('core');
  const { reachable, updated } = useConnectionState();
  // Whether it was lost since the page opened, until "again" has been said for a while.
  const [lost, setLost] = useState(false);
  if (!reachable && !lost) setLost(true);
  useEffect(() => {
    if (!reachable || !lost) return;
    const timer = setTimeout(() => {
      setLost(false);
    }, BACK_SAID_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [reachable, lost]);
  const message = !reachable
    ? t('connection.reconnecting')
    : updated
      ? t('connection.updated')
      : lost
        ? t('connection.reconnected')
        : '';
  return (
    <div className="sr-only" role="status" data-testid="connection-announcer">
      {message}
    </div>
  );
}
