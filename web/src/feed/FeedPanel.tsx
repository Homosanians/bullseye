import { Ellipsis, SlidersHorizontal } from 'lucide-react';
import { useCallback, useId, useMemo, useRef, useState, type SubmitEvent } from 'react';
import { createPortal } from 'react-dom';
import { useApi } from '../api/context';
import type { AlertWhy, BoxEventModel, FeedRow } from '../api/types';
import { FEED_VIEW_NAME_MAX } from '../api/types';
import { Button } from '../components/Button';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Icon } from '../components/Icon';
import { Modal, ModalActions } from '../components/Modal';
import { Popover } from '../components/Popover';
import { KeyValueList } from '../components/SidePanel';
import { TextInput } from '../components/TextInput';
import { Toast, ToastRow } from '../components/Toast';
import { describeError } from '../screens/errors';
import type { CameraNaming } from '../screens/timeline/cameraNaming';
import { useDismiss } from '../screens/useDismiss';
import type { ZoneClock } from '../screens/zoneClock';
import { viewChoice } from './feedChoice';
import { conditionCount, rowEvent } from './feedRows';
import { FeedList, type ListDay } from './FeedList';
import { FeedPicker } from './FeedPicker';
import { FilterSheet, type SheetCamera } from './FilterSheet';
import { useFeed } from './useFeed';
import type { FeedState } from './useFeedState';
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

export interface FeedPanelProps {
  state: FeedState;
  /** The cameras listed: the one camera of its panel, or the grid's. */
  cameraIds: readonly string[];
  /** The cameras the sheet may choose among, with their names. */
  sheetCameras: readonly SheetCamera[];
  cameraName: CameraNaming;
  clock: ZoneClock;
  leadInMs: number;
  onPlay: (timeMs: number, event: BoxEventModel) => void;
  now: number;
  day: ListDay | null;
  enabled: boolean;
  /** On a phone: the picker is chips. */
  chips?: boolean;
  /** The kinds the timeline's event filter shows: the list keeps to them. */
  shows?: (event: Pick<BoxEventModel, 'source' | 'kind'>) => boolean;
}

/**
 * The Feed tab beside the timeline: the picker, the filter's button with the count
 * of conditions set, the view's "⋯" (save as view, rename, delete), and the list.
 */
export function FeedPanel({
  state,
  cameraIds,
  sheetCameras,
  cameraName,
  clock,
  leadInMs,
  onPlay,
  now,
  day,
  enabled,
  chips = false,
  shows,
}: FeedPanelProps) {
  const api = useApi();
  const feed = useFeed(state.show, state.filter, cameraIds, enabled, state.time, clock);
  // The list keeps to the kinds the timeline's event filter shows.
  const shownRows = useMemo(
    () => (shows === undefined ? feed.rows : feed.rows.filter((row) => shows(rowEvent(row)))),
    [feed.rows, shows],
  );
  const [sheet, setSheet] = useState(false);
  const [why, setWhy] = useState<{ row: FeedRow; answer: AlertWhy | null; failed: boolean } | null>(
    null,
  );
  const [muted, setMuted] = useState<{ name: string; until: string } | null>(null);
  const count = conditionCount(state.filter, state.time);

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

  return (
    <div className={styles.feedPanel} data-testid="feed-panel">
      <div className={styles.feedBar}>
        <FeedPicker
          choice={state.choice}
          onChoose={state.choose}
          views={state.views.views}
          chips={chips}
        />
        <span className={styles.feedBarActions}>
          <Button
            icon
            aria-label={count === 0 ? 'Filter' : `Filter, ${String(count)} set`}
            title="Filter"
            onClick={() => {
              setSheet(true);
            }}
          >
            <Icon icon={SlidersHorizontal} />
            {count > 0 && (
              <span className={styles.feedCount} aria-hidden="true">
                {count}
              </span>
            )}
          </Button>
          <ViewMenu state={state} />
        </span>
      </div>
      <FeedList
        show={state.show}
        rows={shownRows}
        cameraName={cameraName}
        clock={clock}
        leadInMs={leadInMs}
        onPlay={(timeMs, row) => {
          onPlay(timeMs, rowEvent(row));
        }}
        loading={feed.loading}
        done={feed.done}
        failed={feed.failed}
        onMore={feed.more}
        now={now}
        day={day}
        onWhy={onWhy}
        onMute={onMute}
      />
      {sheet && (
        <FilterSheet
          show={state.show}
          filter={state.filter}
          onChange={state.setFilter}
          time={state.time}
          onTimeChange={state.setTime}
          cameras={sheetCameras}
          onClose={() => {
            setSheet(false);
          }}
        />
      )}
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
    </div>
  );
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

/** The "⋯" beside the picker: save the filter as a view; on a view, save its changes, rename it, delete it. */
function ViewMenu({ state }: { state: FeedState }) {
  const [open, setOpen] = useState(false);
  const [naming, setNaming] = useState<'new' | 'rename' | null>(null);
  const [deleting, setDeleting] = useState(false);
  const root = useRef<HTMLSpanElement>(null);
  const [anchor, setAnchor] = useState<HTMLButtonElement | null>(null);
  const menuId = useId();
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) anchor?.focus();
    },
    [anchor],
  );
  useDismiss(open, root, close);
  const { view } = state;
  // A view lists detections: a view is saved from Detections, or from another view.
  const canSave = state.choice === 'detections' || view !== null;
  if (!canSave) return null;
  const item = (label: string, act: () => void) => (
    <button
      type="button"
      role="menuitem"
      className={styles.feedMenuItem}
      onClick={() => {
        setOpen(false);
        act();
      }}
    >
      {label}
    </button>
  );
  return (
    <span ref={root} className={styles.feedMore}>
      <Button
        ref={setAnchor}
        icon
        aria-label="View"
        title="View"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        onClick={() => {
          setOpen((last) => !last);
        }}
      >
        <Icon icon={Ellipsis} />
      </Button>
      {open && (
        <Popover
          anchor={anchor}
          id={menuId}
          placement="bottom-end"
          className={styles.feedMenu}
          role="menu"
          aria-label="View"
        >
          {view !== null &&
            state.changed &&
            item('Save changes', () => {
              void state.views.update(view, state.filter);
            })}
          {item('Save as view', () => {
            setNaming('new');
          })}
          {view !== null &&
            item('Rename view', () => {
              setNaming('rename');
            })}
          {view !== null &&
            item('Delete view', () => {
              setDeleting(true);
            })}
        </Popover>
      )}
      {naming !== null && (
        <NameDialog
          title={naming === 'new' ? 'Save as view' : 'Rename view'}
          initial={naming === 'rename' ? (view?.name ?? '') : ''}
          onCancel={() => {
            setNaming(null);
          }}
          onSave={async (name) => {
            if (naming === 'rename' && view !== null) {
              await state.views.rename(view, name);
            } else {
              const saved = await state.views.save(name, state.filter);
              state.choose(viewChoice(saved.id));
            }
            setNaming(null);
          }}
        />
      )}
      {deleting && view !== null && (
        <ConfirmDialog
          title={`Delete ${view.name}?`}
          confirmLabel="Delete"
          destructive
          onCancel={() => {
            setDeleting(false);
          }}
          onConfirm={() => {
            setDeleting(false);
            void state.views.remove(view).then(() => {
              state.choose('detections');
            });
          }}
        >
          The view goes; the detections stay.
        </ConfirmDialog>
      )}
    </span>
  );
}

function NameDialog({
  title,
  initial,
  onCancel,
  onSave,
}: {
  title: string;
  initial: string;
  onCancel: () => void;
  onSave: (name: string) => Promise<void>;
}) {
  const [name, setName] = useState(initial);
  const [error, setError] = useState<string | undefined>(undefined);
  const [saving, setSaving] = useState(false);
  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    const trimmed = name.trim();
    if (trimmed === '') {
      setError('Give the view a name.');
      return;
    }
    setSaving(true);
    onSave(trimmed).catch((failure: unknown) => {
      setSaving(false);
      const problem = describeError(failure);
      setError(
        ('errors' in problem && Array.isArray(problem.errors)
          ? (problem.errors as { message: string }[])[0]?.message
          : undefined) ?? problem.title,
      );
    });
  };
  return (
    <Modal title={title} onClose={onCancel} compact>
      <form onSubmit={submit} className={styles.feedSheet}>
        <TextInput
          label="Name"
          value={name}
          maxLength={FEED_VIEW_NAME_MAX}
          error={error}
          onChange={(event) => {
            setName(event.target.value);
            setError(undefined);
          }}
        />
        <ModalActions>
          <Button block type="button" onClick={onCancel}>
            Cancel
          </Button>
          <Button block variant="primary" type="submit" disabled={saving}>
            Save
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
