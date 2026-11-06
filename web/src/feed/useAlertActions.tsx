import { useCallback, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { useApi } from '../api/context';
import type { AlertWhy, FeedRow } from '../api/types';
import { Button } from '../components/Button';
import { KeyValueList } from '../components/SidePanel';
import { Modal, ModalActions } from '../components/Modal';
import { Toast, ToastRow } from '../components/Toast';
import type { ZoneClock } from '../screens/zoneClock';
import styles from './feed.module.css';

/** How long a toast that names something stays (design-system/patterns/feedback.md). */
const TOAST_MS = 8000;
/** "Mute this rule for 1 h". */
export const MUTE_MINUTES = 60;

/** Why a push was not sent or was held, in words. */
const REASON_WORDS: Record<AlertWhy['push']['reasons'][number], string> = {
  'push-off': 'the rule does not push',
  'armed-only': 'the rule pushes only while armed',
  muted: 'you muted the rule',
  cooldown: 'the rule waits between pushes',
  'camera-break': "the camera's break between notices",
  'already-pushed-for-track': 'you were already told of this object',
  'not-opted-in': 'you have not turned on its notices',
  'rule-deleted': 'the rule was deleted',
};

export function pushWords(push: AlertWhy['push']): string {
  const reasons = push.reasons.map((reason) => REASON_WORDS[reason]).join('; ');
  if (push.state === 'pushed') return reasons === '' ? 'Pushed' : `Pushed (${reasons})`;
  if (push.state === 'held') return reasons === '' ? 'Held' : `Held: ${reasons}`;
  return reasons === '' ? 'Not sent' : `Not sent: ${reasons}`;
}

export interface AlertActions {
  /** Opens "Why is this here?" for an alert row. */
  onWhy: (row: FeedRow) => void;
  /** Mutes the row's rule for an hour, and says so in a toast. */
  onMute: (row: FeedRow) => void;
  /** The dialog and the toast, to be put once where the actions are used. */
  layer: ReactNode;
}

/**
 * An alert's actions, shared by the feed beside the timeline and the Events page's
 * player pane: "Why is this here?" (a dialog of the server's answer) and "Mute this rule for 1 h"
 * (no question; a toast "Muted until 14:05" with the rule's name).
 */
export function useAlertActions(clock: ZoneClock): AlertActions {
  const api = useApi();
  const [why, setWhy] = useState<{ row: FeedRow; answer: AlertWhy | null; failed: boolean } | null>(
    null,
  );
  const [muted, setMuted] = useState<{ name: string; until: string } | null>(null);

  const onWhy = useCallback(
    (row: FeedRow) => {
      setWhy({ row, answer: null, failed: false });
      api.getAlertWhy(row.id).then(
        (answer) => {
          setWhy((was) => (was?.row.id === row.id ? { row, answer, failed: false } : was));
        },
        () => {
          setWhy((was) => (was?.row.id === row.id ? { row, answer: null, failed: true } : was));
        },
      );
    },
    [api],
  );
  const onMute = useCallback(
    (row: FeedRow) => {
      if (row.ruleId === undefined) return;
      const name = row.ruleName ?? 'The rule';
      api.muteAlertRule(row.ruleId, MUTE_MINUTES).then(
        ({ mutedUntil }) => {
          setMuted({ name, until: clock.minute(Date.parse(mutedUntil)) });
        },
        () => {
          setMuted({ name, until: '' });
        },
      );
    },
    [api, clock],
  );

  const layer = (
    <>
      {why && (
        <Modal
          title="Why is this here?"
          onClose={() => {
            setWhy(null);
          }}
        >
          <WhyAnswer why={why} />
          <ModalActions>
            <Button
              block
              variant="primary"
              onClick={() => {
                setWhy(null);
              }}
            >
              Close
            </Button>
          </ModalActions>
        </Modal>
      )}
      {createPortal(
        <div aria-live="polite" data-toasts="" className={styles.feedToastCorner}>
          {muted && (
            <Toast
              title={
                muted.until === '' ? 'The rule could not be muted' : `Muted until ${muted.until}`
              }
              dismissAfterMs={TOAST_MS}
              onDismiss={() => {
                setMuted(null);
              }}
            >
              <ToastRow done={muted.until !== ''}>{muted.name}</ToastRow>
            </Toast>
          )}
        </div>,
        document.body,
      )}
    </>
  );
  return { onWhy, onMute, layer };
}

function WhyAnswer({ why }: { why: { row: FeedRow; answer: AlertWhy | null; failed: boolean } }) {
  if (why.failed) return <p className={styles.feedNote}>The reason could not be loaded.</p>;
  const answer = why.answer;
  if (answer === null) return <p className={styles.feedEmpty}>Loading…</p>;
  const zones = answer.matched.zones.map((zone) => zone.name ?? zone.id).join(', ');
  const items = [
    {
      key: 'rule',
      label: 'Rule',
      value: answer.ruleExists ? answer.ruleName : `${answer.ruleName} (deleted)`,
    },
    ...(answer.conditions
      ? [{ key: 'conditions', label: 'Matches', value: answer.conditions }]
      : []),
    ...(zones === '' ? [] : [{ key: 'zones', label: 'Zones', value: zones }]),
    ...(answer.matched.label === null
      ? []
      : [{ key: 'label', label: 'Label', value: answer.matched.label }]),
    ...(answer.matched.score === null
      ? []
      : [
          {
            key: 'score',
            label: 'Confidence',
            value: `${String(Math.round(answer.matched.score * 100))}%`,
          },
        ]),
    {
      key: 'priority',
      label: 'Priority',
      value: answer.priority === 'urgent' ? 'Urgent' : 'Normal',
    },
    { key: 'push', label: 'Push', value: pushWords(answer.push) },
  ];
  return <KeyValueList items={items} />;
}
