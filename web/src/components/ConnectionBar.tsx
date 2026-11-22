import { useContext } from 'react';
import { useTranslation } from 'react-i18next';
import { ConnectionContext, useConnectionState } from '../api/connection';
import { Button } from './Button';
import { cx } from './cx';
import styles from './ConnectionBar.module.css';

/**
 * The app's one word on the connection (patterns/feedback.md, Connection): while the box cannot be
 * reached, a calm pill at the top, a spinner and "Reconnecting to the box…", in muted colours;
 * after it came back running another version, "Bullseye was updated." with a Reload button. It
 * never reloads by itself: the user may be typing. Nothing while all is well.
 */
export function ConnectionBar({
  placement = 'page',
}: {
  /** Over the page, under the top bar (the app); `inline` in the flow (the design system page). */
  placement?: 'page' | 'inline';
}) {
  const { t } = useTranslation('core');
  const connection = useContext(ConnectionContext);
  const { reachable, updated } = useConnectionState();
  if (reachable && !updated) return null;
  return (
    <div
      className={cx(styles.bar, placement === 'inline' && styles.inline)}
      role="status"
      data-testid="connection-bar"
    >
      {!reachable ? (
        <>
          <span className={styles.spinner} aria-hidden="true" />
          <span>{t('connection.reconnecting')}</span>
        </>
      ) : (
        <>
          <span>{t('connection.updated')}</span>
          <Button variant="link" onClick={() => connection?.reload()}>
            {t('connection.reload')}
          </Button>
        </>
      )}
    </div>
  );
}
