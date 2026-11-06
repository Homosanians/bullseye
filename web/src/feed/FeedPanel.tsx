import { SlidersHorizontal } from 'lucide-react';
import { useMemo, useState, type SubmitEvent } from 'react';
import { usePermissions } from '../api/permissions';
import type { BoxEventModel } from '../api/types';
import { FEED_VIEW_NAME_MAX } from '../api/types';
import { Button } from '../components/Button';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Icon } from '../components/Icon';
import { Modal, ModalActions } from '../components/Modal';
import { MenuButton } from '../components/MenuButton';
import { TextInput } from '../components/TextInput';
import { navigate } from '../navigation';
import { ruleHref } from '../screens/events/eventsAddress';
import { keepSeed } from '../screens/alerts/ruleDraft';
import { describeError } from '../screens/errors';
import type { CameraNaming } from '../screens/timeline/cameraNaming';
import type { ZoneClock } from '../screens/zoneClock';
import { viewChoice } from './feedChoice';
import { conditionCount, rowEvent } from './feedRows';
import { FeedList, type ListDay } from './FeedList';
import { FeedPicker } from './FeedPicker';
import { FilterSheet, type SheetCamera } from './FilterSheet';
import { useAlertActions } from './useAlertActions';
import { useFeed } from './useFeed';
import type { FeedState } from './useFeedState';
import styles from './feed.module.css';

export { MUTE_MINUTES, pushWords } from './useAlertActions';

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
  const feed = useFeed(state.show, state.filter, cameraIds, enabled, state.time, clock);
  // The list keeps to the kinds the timeline's event filter shows.
  const shownRows = useMemo(
    () => (shows === undefined ? feed.rows : feed.rows.filter((row) => shows(rowEvent(row)))),
    [feed.rows, shows],
  );
  const [sheet, setSheet] = useState(false);
  const count = conditionCount(state.filter, state.time);
  const { onWhy, onMute, layer } = useAlertActions(clock);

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
      {layer}
    </div>
  );
}

/**
 * The "⋯" beside the picker: save the filter as a view; on a view, save its changes, rename it,
 * delete it; for an administrator, "Make this an alert rule", the editor filled in with the filter.
 * The Events page shows it beside its list's title, with the filter its conditions make.
 */
export function ViewMenu({
  state,
  unsavedReason,
}: {
  state: Pick<FeedState, 'choice' | 'view' | 'changed' | 'filter' | 'views' | 'choose'>;
  /**
   * Where a view cannot be saved (Alerts, All events): "Save as view" is shown off, with this
   * reason under it, in place of no menu (the Events page; the feed beside the timeline hides it).
   */
  unsavedReason?: string;
}) {
  const { isAdmin } = usePermissions();
  const [naming, setNaming] = useState<'new' | 'rename' | null>(null);
  const [deleting, setDeleting] = useState(false);
  const { view } = state;
  // A view lists detections: a view is saved from Detections, or from another view.
  const canSave = state.choice === 'detections' || view !== null;
  if (!canSave && unsavedReason === undefined) return null;
  const options = !canSave
    ? [
        { value: 'new', label: 'Save as view', disabled: true },
        { value: 'reason', label: unsavedReason ?? '', disabled: true },
      ]
    : [
        ...(view !== null && state.changed ? [{ value: 'save', label: 'Save changes' }] : []),
        { value: 'new', label: 'Save as view' },
        ...(view !== null
          ? [
              { value: 'rename', label: 'Rename view' },
              { value: 'delete', label: 'Delete view' },
            ]
          : []),
        ...(isAdmin ? [{ value: 'rule', label: 'Make this an alert rule' }] : []),
      ];
  return (
    <span className={styles.feedMore}>
      <MenuButton
        label="View"
        menuLabel="View"
        options={options}
        onChoose={(value) => {
          if (value === 'save' && view !== null) void state.views.update(view, state.filter);
          else if (value === 'new') setNaming('new');
          else if (value === 'rename') setNaming('rename');
          else if (value === 'delete') setDeleting(true);
          else if (value === 'rule') {
            keepSeed({ name: view?.name ?? '', filter: state.filter });
            navigate(ruleHref('new'));
          }
        }}
      />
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
