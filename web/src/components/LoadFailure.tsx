import { CloudOff } from 'lucide-react';
import { useContext, useEffect, useRef, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { isUnreachable } from '../api/client';
import { ConnectionContext, useReconnected } from '../api/connection';
import { EmptyState } from './EmptyState';
import styles from './LoadFailure.module.css';

export interface LoadFailureProps {
  /** Why the load failed. */
  error: unknown;
  /** Loads again: called when the box answers again, and by "Try now". */
  onRetry: () => void;
  /** The screen's own message for a real error (a 4xx, a refused request), shown as it was. */
  children: ReactNode;
  /**
   * A part of a screen that holds data or sits beside it (a "Load more" row, a strip, marks on
   * the scroller): nothing is shown while the box is away, the bar at the top says it, and it
   * loads again when the box answers.
   */
  quiet?: boolean;
  /** Inside a dialog or a card: the same state in its own room, not centred in half the screen. */
  inline?: boolean;
}

/**
 * A load that failed (patterns/feedback.md, Connection). When the box could not be reached, a
 * centred EmptyState says so calmly ("Can't reach the box"), or nothing at all where `quiet`, and
 * it loads again by itself as soon as the box answers; the bar at the top says the rest. Any
 * other failure is the screen's own message, `children`, unchanged.
 */
export function LoadFailure({
  error,
  onRetry,
  children,
  quiet = false,
  inline = false,
}: LoadFailureProps) {
  const unreachable = isUnreachable(error);
  useReconnected(() => {
    if (unreachable) onRetry();
  });
  // The box answered again before this was shown (another call got through first): the recovery
  // already passed, so the load is asked again at once rather than waiting on one that is over.
  const connection = useContext(ConnectionContext);
  const retry = useRef(onRetry);
  useEffect(() => {
    retry.current = onRetry;
  });
  useEffect(() => {
    if (unreachable && connection !== null && connection.getState().reachable) retry.current();
  }, [unreachable, connection, error]);
  if (!unreachable) return <>{children}</>;
  if (quiet) return null;
  return <Unreachable onRetry={onRetry} inline={inline} />;
}

/**
 * The centred connection state itself, for a screen that has nothing to show while the box is
 * away even though no load of its own failed (it waits on another list): "Can't reach the box",
 * the muted line under it, and a quiet "Try now".
 */
export function Unreachable({
  onRetry,
  inline = false,
}: {
  onRetry: () => void;
  inline?: boolean;
}) {
  const { t } = useTranslation('core');
  const connection = useContext(ConnectionContext);
  return (
    <div className={inline ? undefined : styles.centre}>
      <EmptyState
        icon={CloudOff}
        detail={t('connection.unreachableDetail')}
        action={{
          label: t('connection.tryNow'),
          onClick: () => {
            if (connection === null || connection.getState().reachable) onRetry();
            else connection.retryNow();
          },
        }}
      >
        {t('connection.unreachable')}
      </EmptyState>
    </div>
  );
}
