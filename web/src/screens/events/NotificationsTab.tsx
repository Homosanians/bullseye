import { BellOff, HardDrive, PowerOff, Search, ServerCrash, Video, VideoOff } from 'lucide-react';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type {
  Device,
  FilterSubscription,
  FilterSubscriptionDraft,
  NoticeLogRow,
  SavedFilter,
  SubscriptionActivity,
  UserSummary,
} from '../../api/types';
import { PHONE_QUERY } from '../../breakpoints';
import { Button, useConfirmation } from '../../components/Button';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { IconTile, type IconTileTone } from '../../components/IconTile';
import { SearchField } from '../../components/SearchField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { SettingGroup } from '../../components/SettingRow';
import { SidePanel } from '../../components/SidePanel';
import { useMediaQuery } from '../../components/useMediaQuery';
import { useSaveFailures } from '../../components/saveFailure';
import { SwitchRow } from '../../filters/SettingRows';
import {
  CHANNEL_WORDS,
  LEVEL_WORDS,
  MAY_NOT_LEAVE,
  SubscriptionForm,
  subscriptionWords,
} from '../../filters/SubscriptionForm';
import { refusalWords } from '../../filters/problems';
import { isSystemFilter, useFilters } from '../../filters/useFilters';
import { formatDateTime } from '../../time/boxTime';
import { filterHref } from './eventsAddress';
import {
  activityText,
  groupsByCamera,
  groupsByKind,
  isPaused,
  lastFiredText,
  noticeRows,
  searched,
  systemTriggerOf,
  valueText,
  type BoxTrigger,
  type NoticeRow,
} from './notificationRows';
import styles from '../settings/notifications.module.css';
import tab from './notificationsTab.module.css';

/** Search shows past this many rows: a short list is read at a glance. */
export const SEARCH_FROM_ROWS = 10;

/** The box's own notices' tiles (approved): the only rows with an icon. */
const BOX_TILES: Readonly<Record<BoxTrigger, { icon: typeof Video; tone: IconTileTone }>> = {
  camera_offline: { icon: VideoOff, tone: 'danger' },
  camera_online: { icon: Video, tone: 'success' },
  recorder_unreachable: { icon: ServerCrash, tone: 'warning' },
  bullseye_offline: { icon: PowerOff, tone: 'danger' },
  storage_problem: { icon: HardDrive, tone: 'warning' },
};

const HOUR_MS = 3_600_000;

/** The whole of a subscription as a draft: a PUT replaces it, so what is left out would be lost. */
function draftOf(
  subscription: FilterSubscription,
  change: Partial<FilterSubscriptionDraft>,
): FilterSubscriptionDraft {
  return {
    channels: subscription.followsLevel ? null : subscription.channels,
    level: subscription.level,
    breakSeconds: subscription.breakSeconds,
    pausedUntil: subscription.pausedUntil,
    ...change,
  };
}

/** My subscriptions and my notices per filter, read once and kept as the tab changes them. */
function useMyNotices() {
  const api = useApi();
  const [mine, setMine] = useState<ReadonlyMap<string, FilterSubscription> | null>(null);
  const [activity, setActivity] = useState<ReadonlyMap<string, SubscriptionActivity>>(new Map());
  useEffect(() => {
    let live = true;
    api.listMySubscriptions().then(
      (list) => {
        if (live) setMine(new Map(list.map((one) => [one.filterId, one])));
      },
      () => {
        if (live) setMine(new Map());
      },
    );
    api.getMySubscriptionActivity().then(
      (list) => {
        if (live) setActivity(new Map(list.map((one) => [one.filterId, one])));
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api]);
  const put = useCallback((filterId: string, subscription: FilterSubscription | null) => {
    setMine((was) => {
      const next = new Map(was ?? []);
      if (subscription === null) next.delete(filterId);
      else next.set(filterId, subscription);
      return next;
    });
  }, []);
  return { mine, activity, put };
}

/**
 * One filter's panel (the approved layout): the name, its notices today and
 * the last one's time, the subscription's fields (urgency, channels as in Settings or custom for
 * this filter, at most once every), then "Send a test" and "Pause 1 h" as plain text buttons and
 * a plain "Edit the filter" link. Docked on a wide screen, the whole screen on a phone.
 */
export function NotificationPanel({
  row,
  now,
  onSave,
  onClose,
}: {
  row: NoticeRow;
  now: number;
  onSave: (draft: FilterSubscriptionDraft) => Promise<void>;
  onClose: () => void;
}) {
  const api = useApi();
  const phone = useMediaQuery(PHONE_QUERY);
  const tested = useConfirmation();
  const paused = useConfirmation();
  const failures = useSaveFailures();
  const [testing, setTesting] = useState(false);
  const [pausing, setPausing] = useState(false);
  const { subscription, filter } = row;
  const pausedNow = subscription !== null && isPaused(subscription, now);
  const editable = systemTriggerOf(filter) === null;

  const test = () => {
    if (subscription === null) return;
    setTesting(true);
    api.testSubscription(subscription.id).then(
      (answer) => {
        setTesting(false);
        if (answer.sent > 0) {
          failures.succeed('test');
          tested.confirm('Sent');
        } else failures.fail('test', 'Send a test', answer.problem ?? 'It was not sent.');
      },
      (failure: unknown) => {
        setTesting(false);
        failures.fail('test', 'Send a test', refusalWords(failure));
      },
    );
  };

  const pause = () => {
    if (subscription === null) return;
    setPausing(true);
    const until = pausedNow ? null : new Date(Date.now() + HOUR_MS).toISOString();
    onSave(draftOf(subscription, { pausedUntil: until })).then(
      () => {
        setPausing(false);
        failures.succeed('pause');
        paused.confirm(until === null ? 'Resumed' : 'Paused');
      },
      (failure: unknown) => {
        setPausing(false);
        failures.fail('pause', 'Pause 1 h', refusalWords(failure));
      },
    );
  };

  return (
    <SidePanel title={row.name} mode={phone ? 'modal' : 'docked'} onClose={onClose}>
      <div className={tab.panel}>
        <p className={tab.panelActivity}>{activityText(row.activity, now)}</p>
        <SubscriptionForm
          key={`${filter.id}:${subscription?.id ?? 'none'}`}
          value={subscription}
          pause={false}
          onSave={(draft) =>
            // The form has no pause of its own: the subscription's stays as it is.
            onSave({ ...draft, pausedUntil: subscription?.pausedUntil ?? null })
          }
        />
        {subscription !== null && (
          <div className={tab.panelActions}>
            <Button
              variant="text"
              busy={testing}
              confirmed={tested.confirmed}
              saveFailure={failures.of('test')}
              onClick={test}
            >
              Send a test
            </Button>
            <Button
              variant="text"
              busy={pausing}
              confirmed={paused.confirmed}
              saveFailure={failures.of('pause')}
              onClick={pause}
            >
              {pausedNow ? 'Resume' : 'Pause 1 h'}
            </Button>
          </div>
        )}
        {editable && (
          <a className={tab.panelLink} href={filterHref(filter.id)}>
            Edit the filter
          </a>
        )}
        {failures.announcer}
      </div>
    </SidePanel>
  );
}

type View = 'filters' | 'cameras';

/**
 * The Events page's Notifications tab (the approved design): everything that
 * can notify me, grouped (the box's own notices, then System, Mine, Shared, Other people's), or by
 * camera. Each row: the box's notices' icon tile, the name in plain words, the urgency (and an
 * override's channels) under it, when it last fired and a switch; a row that is off is quieter.
 * A press on a row opens its panel. Search shows once the list is long.
 */
export function NotificationsList({ devices }: { devices: readonly Device[] | null }) {
  const api = useApi();
  const { me } = usePermissions();
  const filters = useFilters();
  const { mine, activity, put } = useMyNotices();
  const failures = useSaveFailures();
  const [view, setView] = useState<View>('filters');
  const [searching, setSearching] = useState(false);
  const [words, setWords] = useState('');
  const [openId, setOpenId] = useState<string | null>(null);
  const [now] = useState(() => Date.now());
  const phone = useMediaQuery(PHONE_QUERY);

  const rows = useMemo(
    () => (mine === null ? [] : noticeRows(filters.filters, me?.id, mine, activity)),
    [filters.filters, me?.id, mine, activity],
  );
  const grouped =
    view === 'filters'
      ? groupsByKind(rows, filters.lists.groups)
      : groupsByCamera(rows, devices ?? [], filters.lists.groups);
  const shown = searching ? searched(grouped, words) : grouped;
  const open = rows.find((row) => row.filter.id === openId) ?? null;
  const ready = filters.loaded && mine !== null;

  const save = async (filter: SavedFilter, draft: FilterSubscriptionDraft) => {
    put(filter.id, await api.putMyFilterSubscription(filter.id, draft));
  };

  const flip = (row: NoticeRow, on: boolean) => {
    const was = row.subscription;
    const id = row.filter.id;
    const done = on
      ? api.putMyFilterSubscription(id, { channels: null, level: 'normal' }).then((made) => {
          put(id, made);
        })
      : api.leaveMyFilterSubscription(id).then(() => {
          put(id, null);
        });
    done.then(
      () => {
        failures.succeed(id);
      },
      (failure: unknown) => {
        put(id, was);
        failures.fail(id, row.name, refusalWords(failure));
      },
    );
  };

  return (
    <section
      className={tab.tab}
      aria-labelledby="notifications-title"
      data-docked={open !== null && !phone ? '' : undefined}
    >
      <div className={tab.head}>
        <h2 id="notifications-title" className={tab.title}>
          Notifications
        </h2>
        <div className={tab.tools}>
          {rows.length > SEARCH_FROM_ROWS && (
            <Button
              variant="text"
              icon
              aria-label="Search"
              aria-pressed={searching}
              onClick={() => {
                setSearching((was) => !was);
                setWords('');
              }}
            >
              <Icon icon={Search} />
            </Button>
          )}
          <SegmentedControl
            label="Group by"
            options={[
              { value: 'filters', label: 'Filters' },
              { value: 'cameras', label: 'Cameras' },
            ]}
            value={view}
            onChange={setView}
          />
        </div>
      </div>
      {searching && (
        <SearchField
          label="Search notifications"
          placeholder="Search"
          value={words}
          className={tab.search}
          // The field opens on a press of the search button: the typing goes there at once.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          onChange={(event) => {
            setWords(event.target.value);
          }}
        />
      )}
      {ready && shown.length === 0 && (
        <EmptyState icon={searching ? Search : BellOff}>
          {searching && words.trim() !== ''
            ? 'Nothing with these words'
            : 'Nothing can notify you yet'}
        </EmptyState>
      )}
      {shown.map((group) => (
        <div key={group.key} className={tab.group}>
          <h3 className={tab.groupTitle}>{group.label}</h3>
          <ul className={tab.list} aria-label={group.label}>
            {group.rows.map((row) => {
              const tile = row.box === null ? null : BOX_TILES[row.box];
              const subscription = row.subscription;
              const locked = subscription !== null && !subscription.mayLeave;
              return (
                <li key={`${group.key}:${row.filter.id}`} className={tab.item}>
                  <SwitchRow
                    label={row.name}
                    detail={
                      valueText(subscription, now) + (locked ? ', set by an administrator' : '')
                    }
                    meta={lastFiredText(row.activity?.lastAt, now)}
                    leading={
                      tile === null ? undefined : <IconTile icon={tile.icon} tone={tile.tone} />
                    }
                    quiet={subscription === null}
                    checked={subscription !== null}
                    disabled={locked}
                    title={locked ? MAY_NOT_LEAVE : undefined}
                    saveFailure={failures.of(row.filter.id)}
                    onOpen={() => {
                      setOpenId(row.filter.id);
                    }}
                    onChange={(on) => {
                      flip(row, on);
                    }}
                  />
                </li>
              );
            })}
          </ul>
        </div>
      ))}
      {failures.announcer}
      {open !== null && (
        <NotificationPanel
          row={open}
          now={now}
          onSave={(draft) => save(open.filter, draft)}
          onClose={() => {
            setOpenId(null);
          }}
        />
      )}
    </section>
  );
}

/** One subscription's row: the filter, the subscription in words, and its form in place. */
function SubscriptionRow({
  filter,
  subscription,
  onSave,
  onLeave,
  leaveLabel,
  pause,
  others = false,
}: {
  filter: SavedFilter | null;
  filterName: string;
  subscription: FilterSubscription | null;
  onSave: Parameters<typeof SubscriptionForm>[0]['onSave'];
  onLeave?: () => Promise<void>;
  leaveLabel?: string;
  pause?: boolean;
  /** An admin's view of someone's: says whose it is, "Their own" or "Set by admin". */
  others?: boolean;
}) {
  const [open, setOpen] = useState(false);
  return (
    <li className={styles.subscriptionRow}>
      <div className={styles.subscriptionHead}>
        <span className={styles.subscriptionName}>
          {filter !== null && !isSystemFilter(filter) ? (
            <a href={filterHref(filter.id)}>{filter.name}</a>
          ) : (
            (filter?.name ?? 'A filter')
          )}
        </span>
        <span className={styles.subscriptionWords}>
          {subscription === null ? 'Off' : subscriptionWords(subscription)}
          {subscription === null
            ? ''
            : subscription.setBy === 'admin'
              ? ', set by admin'
              : others
                ? ', their own'
                : ''}
        </span>
        {!open && (
          <Button
            variant="link"
            onClick={() => {
              setOpen(true);
            }}
          >
            {subscription === null ? 'Notify me' : 'Change'}
          </Button>
        )}
      </div>
      {open && (
        <SubscriptionForm
          value={subscription}
          pause={pause}
          whose={pause ? 'mine' : 'theirs'}
          leaveLabel={leaveLabel}
          onCancel={() => {
            setOpen(false);
          }}
          onSave={async (draft) => {
            await onSave(draft);
            setOpen(false);
          }}
          {...(onLeave === undefined
            ? {}
            : {
                onLeave: async () => {
                  await onLeave();
                  setOpen(false);
                },
              })}
        />
      )}
    </li>
  );
}

/**
 * For administrators: Subscriptions of others, per user. An administrator may set a
 * subscription for someone (`may_leave`), change it or remove it; each such write is audited.
 */
export function OthersSubscriptionsCard() {
  const api = useApi();
  const { me } = usePermissions();
  const filters = useFilters();
  const [users, setUsers] = useState<readonly UserSummary[]>([]);
  const [all, setAll] = useState<readonly FilterSubscription[] | null>(null);
  const [userId, setUserId] = useState('');
  const [adding, setAdding] = useState('');

  const read = useCallback(() => {
    api.listSubscriptions().then(setAll, () => {
      setAll([]);
    });
  }, [api]);
  useEffect(() => {
    let live = true;
    api.listUsers().then(
      (list) => {
        if (live) setUsers(list.filter((user) => user.id !== me?.id));
      },
      () => undefined,
    );
    api.listSubscriptions().then(
      (list) => {
        if (live) setAll(list);
      },
      () => {
        if (live) setAll([]);
      },
    );
    return () => {
      live = false;
    };
  }, [api, me?.id]);

  const chosen = userId !== '' ? userId : (users[0]?.id ?? '');
  const theirs = (all ?? []).filter((one) => one.userId === chosen);
  // Public filters, the built-ins and the system ones: what someone else can read.
  const offered = [
    ...filters.lists.system,
    ...filters.lists.builtIns,
    ...filters.lists.shown,
    ...filters.lists.hidden,
  ].filter((filter) => filter.visibility === 'public' && filter.created !== '');
  const nameOf = (id: string) => offered.find((filter) => filter.id === id) ?? filters.find(id);

  if (users.length === 0) return null;
  return (
    <SettingGroup title="Subscriptions of others">
      <Select
        label="User"
        options={users.map((user) => ({ value: user.id, label: user.name }))}
        value={chosen}
        onChange={(event) => {
          setUserId(event.target.value);
        }}
      />
      {all === null ? null : (
        <ul className={styles.subscriptionList} aria-label="Their subscriptions">
          {theirs.length === 0 && <li className={styles.subscriptionNote}>None yet.</li>}
          {theirs.map((subscription) => {
            const filter = nameOf(subscription.filterId);
            return (
              <SubscriptionRow
                key={subscription.id}
                filter={filter}
                filterName={filter?.name ?? subscription.filterId}
                subscription={subscription}
                pause={false}
                others
                leaveLabel="Remove"
                onSave={async (draft) => {
                  await api.putSubscription({
                    userId: chosen,
                    filterId: subscription.filterId,
                    channels: draft.channels,
                    ...(draft.level === undefined ? {} : { level: draft.level }),
                    breakSeconds: draft.breakSeconds ?? null,
                    quietHours: draft.quietHours ?? null,
                  });
                  read();
                }}
                onLeave={async () => {
                  await api.deleteSubscription(subscription.id);
                  read();
                }}
              />
            );
          })}
        </ul>
      )}
      <Select
        label="Subscribe them to"
        options={[
          { value: '', label: 'Choose a filter…' },
          ...offered
            .filter((filter) => !theirs.some((one) => one.filterId === filter.id))
            .map((filter) => ({ value: filter.id, label: filter.name })),
        ]}
        value={adding}
        onChange={(event) => {
          setAdding(event.target.value);
        }}
      />
      {adding !== '' && (
        <SubscriptionForm
          key={`${chosen}:${adding}`}
          value={null}
          pause={false}
          newLabel="Subscribe them"
          whose="theirs"
          onCancel={() => {
            setAdding('');
          }}
          onSave={async (draft) => {
            await api.putSubscription({
              userId: chosen,
              filterId: adding,
              channels: draft.channels,
              ...(draft.level === undefined ? {} : { level: draft.level }),
              breakSeconds: draft.breakSeconds ?? null,
              quietHours: draft.quietHours ?? null,
            });
            setAdding('');
            read();
          }}
        />
      )}
    </SettingGroup>
  );
}

const RESULT_WORDS: Record<string, string> = {
  sending: 'Sending',
  sent: 'Sent',
  pending: 'Waiting',
  failed: 'Failed',
  skipped: 'Skipped',
  no_channel: 'No channel reached you',
};

/** A row's result in words: what the delivery settings did first (held, paused), then the send's own state. */
export function noticeResultWords(row: Pick<NoticeLogRow, 'result' | 'delivery'>): string {
  if (row.delivery === 'held') return 'Held in quiet hours';
  if (row.delivery === 'paused') return 'Paused';
  const words = RESULT_WORDS[row.result] ?? row.result;
  return row.delivery === 'silent' && row.result === 'sent' ? 'Sent silently' : words;
}

/**
 * Notices sent (R6): mine, and everyone's for an administrator: the filter, its
 * revision, the channel, the level and the result, newest first. The owner: "Keep a log for pushes to see the truth".
 */
export function NoticeLogCard() {
  const api = useApi();
  const { isAdmin } = usePermissions();
  const filters = useFilters();
  const [rows, setRows] = useState<readonly NoticeLogRow[] | null>(null);
  const [next, setNext] = useState<string | undefined>(undefined);
  const [failed, setFailed] = useState(false);
  const [users, setUsers] = useState<ReadonlyMap<string, string>>(new Map());

  useEffect(() => {
    let live = true;
    api.getNoticeLog({ limit: 50 }).then(
      (page) => {
        if (!live) return;
        setRows(page.items);
        setNext(page.next);
      },
      () => {
        if (live) setFailed(true);
      },
    );
    if (isAdmin)
      api.listUsers().then(
        (list) => {
          if (live) setUsers(new Map(list.map((user) => [user.id, user.name])));
        },
        () => undefined,
      );
    return () => {
      live = false;
    };
  }, [api, isAdmin]);

  const more = () => {
    if (next === undefined) return;
    api.getNoticeLog({ limit: 50, before: next }).then(
      (page) => {
        setRows((was) => [...(was ?? []), ...page.items]);
        setNext(page.next);
      },
      () => {
        setFailed(true);
      },
    );
  };
  const filterName = (id: string) =>
    filters.find(id)?.name ??
    filters.lists.system.find((filter) => filter.id === id)?.name ??
    'A filter no longer listed';

  return (
    <SettingGroup title="Notices sent">
      <p className={styles.subscriptionNote}>
        {isAdmin ? "Everyone's notices" : 'Your notices'}, newest first, with the revision of the
        filter each was sent by.
      </p>
      {failed && <p className={styles.subscriptionNote}>The notices could not be read.</p>}
      {rows !== null && rows.length === 0 && (
        <p className={styles.subscriptionNote}>No notice has been sent yet.</p>
      )}
      {rows !== null && rows.length > 0 && (
        <div className={styles.noticeTableWrap}>
          <table className={styles.noticeTable}>
            <thead>
              <tr>
                <th scope="col">Sent</th>
                {isAdmin && <th scope="col">To</th>}
                <th scope="col">Filter</th>
                <th scope="col">Revision</th>
                <th scope="col">Channel</th>
                <th scope="col">Level</th>
                <th scope="col">Result</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((row) => (
                <tr key={row.id}>
                  <td>{formatDateTime(row.at)}</td>
                  {isAdmin && <td>{users.get(row.userId) ?? row.userId}</td>}
                  <td>{filterName(row.filterId)}</td>
                  <td>{row.filterRevision}</td>
                  <td>
                    {(CHANNEL_WORDS as Record<string, string | undefined>)[row.channel] ??
                      (row.channel === 'no_channel' ? 'None' : row.channel)}
                  </td>
                  <td>{LEVEL_WORDS[row.level]}</td>
                  <td>{noticeResultWords(row)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {next !== undefined && (
        <Button variant="link" onClick={more}>
          Older notices
        </Button>
      )}
    </SettingGroup>
  );
}
