import { BellOff, Plus, Search } from 'lucide-react';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type {
  Device,
  FilterSubscription,
  FilterSubscriptionDraft,
  NoticeLogRow,
  SavedFilter,
  UserSummary,
} from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { SearchField } from '../../components/SearchField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { CompactRows, SettingGroup, SettingRow } from '../../components/SettingRow';
import { usePanelDocks } from '../../components/useMediaQuery';
import {
  CHANNEL_WORDS,
  LEVEL_WORDS,
  SubscriptionForm,
  subscriptionWords,
} from '../../filters/SubscriptionForm';
import { isSystemFilter, useFilters } from '../../filters/useFilters';
import { formatDateTime } from '../../time/boxTime';
import { navigate } from '../../navigation';
import { filterHref, NEW_FILTER_HREF } from './eventsAddress';
import { NotificationPanel } from './NotificationPanel';
import { NoticeGroups, useMyNotices } from './NoticeGroups';
import {
  groupsByCamera,
  groupsByKind,
  loggedFilterName,
  noticeRows,
  plainFilterName,
  searched,
} from './notificationRows';
import styles from '../settings/notifications.module.css';
import tab from './notificationsTab.module.css';

/** Search shows past this many rows: a short list is read at a glance. */
export const SEARCH_FROM_ROWS = 10;

type View = 'filters' | 'cameras';

/**
 * The Events page's Notifications tab (the approved design): everything that
 * can notify me, grouped (the box's own notices, then System, Mine, Shared, Other people's), or by
 * camera. Each row: the box's notices' icon tile, the name in plain words, the urgency (and an
 * override's channels) under it, when it last fired and a switch; a row that is off is quieter.
 * A press on a row opens its panel. Search shows once the list is long.
 */
export function NotificationsList({
  devices,
  openFilterId = null,
}: {
  devices: readonly Device[] | null;
  /** The row whose panel opens with the tab (`#/events/notifications?filter=<id>`). */
  openFilterId?: string | null;
}) {
  const api = useApi();
  const { t } = useTranslation('core');
  const { me } = usePermissions();
  const filters = useFilters();
  const notices = useMyNotices();
  const { mine, activity, put, flip, failures } = notices;
  const [view, setView] = useState<View>('filters');
  const [searching, setSearching] = useState(false);
  const [words, setWords] = useState('');
  const [openId, setOpenId] = useState<string | null>(openFilterId);
  // A new address with a filter opens its panel, as the first one did.
  const [asked, setAsked] = useState(openFilterId);
  if (openFilterId !== asked) {
    setAsked(openFilterId);
    if (openFilterId !== null) setOpenId(openFilterId);
  }
  const [now] = useState(() => Date.now());
  // The list leaves the panel's room only while the panel docks (the same rule as its mode).
  const docks = usePanelDocks();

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
  // A link to a row that is gone (the filter deleted, or no longer mine to use) says so.
  const gone = ready && openId !== null && open === null;

  const save = async (filter: SavedFilter, draft: FilterSubscriptionDraft) => {
    put(filter.id, await api.putMyFilterSubscription(filter.id, draft));
  };

  return (
    <section
      className={tab.tab}
      aria-labelledby="notifications-title"
      data-docked={open !== null && docks ? '' : undefined}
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
      {gone && <Callout tone="info">{t('notificationRows.notListed')}</Callout>}
      {ready && shown.length === 0 && (
        <EmptyState
          icon={searching ? Search : BellOff}
          // Only a tab that has nothing: not a search that found nothing, nor filters not read.
          {...(rows.length > 0 || filters.failed
            ? {}
            : {
                detail: t('notificationRows.newFilterMakes'),
                action: {
                  label: t('filters.newFilter'),
                  icon: Plus,
                  onClick: () => {
                    navigate(NEW_FILTER_HREF);
                  },
                },
              })}
        >
          {searching && words.trim() !== ''
            ? 'Nothing with these words'
            : 'Nothing can notify you yet'}
        </EmptyState>
      )}
      <NoticeGroups
        rows={rows}
        groups={shown}
        now={now}
        notices={notices}
        onOpen={(row) => {
          setOpenId(row.filter.id);
        }}
      />
      {failures.announcer}
      {open !== null && (
        <NotificationPanel
          row={open}
          now={now}
          onSave={(draft) => save(open.filter, draft)}
          onFlip={(on) => {
            flip(open, on);
          }}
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
  filterName,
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
            <a href={filterHref(filter.id)}>{filterName}</a>
          ) : (
            filterName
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
  const { t } = useTranslation('core');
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
      {/* Label left, control at the right end: one edge with the subscriptions listed under it. */}
      <CompactRows value>
        <SettingRow
          kind="choice"
          summary={users.find((user) => user.id === chosen)?.name ?? ''}
          label={t('othersSubscriptions.user')}
        >
          {(ids) => (
            <Select
              id={ids.controlId}
              label={t('othersSubscriptions.user')}
              hideLabel
              options={users.map((user) => ({ value: user.id, label: user.name }))}
              value={chosen}
              onChange={(event) => {
                setUserId(event.target.value);
              }}
            />
          )}
        </SettingRow>
        {all === null ? null : (
          <ul className={styles.subscriptionList} aria-label="Their subscriptions">
            {theirs.length === 0 && (
              <li>
                <EmptyState icon={BellOff} compact>
                  No subscriptions yet
                </EmptyState>
              </li>
            )}
            {theirs.map((subscription) => {
              const filter = nameOf(subscription.filterId);
              return (
                <SubscriptionRow
                  key={subscription.id}
                  filter={filter}
                  filterName={filter ? plainFilterName(filter) : 'A filter'}
                  subscription={subscription}
                  pause={false}
                  others
                  leaveLabel="Remove"
                  onSave={async (draft) => {
                    await api.putSubscription({
                      userId: chosen,
                      filterId: subscription.filterId,
                      channels: draft.channels,
                      ...(draft.nudge === undefined ? {} : { nudge: draft.nudge }),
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
        <SettingRow
          kind="choice"
          summary={
            offered
              .filter((filter) => filter.id === adding)
              .map((filter) => plainFilterName(filter))
              .join('') || t('othersSubscriptions.chooseFilter')
          }
          label={t('othersSubscriptions.subscribeTo')}
        >
          {(ids) => (
            <Select
              id={ids.controlId}
              label={t('othersSubscriptions.subscribeTo')}
              hideLabel
              options={[
                { value: '', label: t('othersSubscriptions.chooseFilter') },
                ...offered
                  .filter((filter) => !theirs.some((one) => one.filterId === filter.id))
                  .map((filter) => ({ value: filter.id, label: plainFilterName(filter) })),
              ]}
              value={adding}
              onChange={(event) => {
                setAdding(event.target.value);
              }}
            />
          )}
        </SettingRow>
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
                ...(draft.nudge === undefined ? {} : { nudge: draft.nudge }),
                breakSeconds: draft.breakSeconds ?? null,
                quietHours: draft.quietHours ?? null,
              });
              setAdding('');
              read();
            }}
          />
        )}
      </CompactRows>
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
 * Notifications sent: mine, and everyone's for an administrator: the filter, its
 * revision, the channel, the level and the result, newest first. The owner: pushes keep a log, so
 * what was sent can be checked.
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
    loggedFilterName(filters.find(id) ?? filters.lists.system.find((filter) => filter.id === id));

  return (
    <SettingGroup title="Notifications sent">
      <p className={styles.subscriptionNote}>
        {isAdmin ? "Everyone's notifications" : 'Your notifications'}, newest first, with the
        revision of the filter each was sent by.
      </p>
      {failed && <p className={styles.subscriptionNote}>The notifications could not be read.</p>}
      {rows !== null && rows.length === 0 && (
        <EmptyState icon={BellOff}>No notifications sent yet</EmptyState>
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
        <div className={tab.noticeMore}>
          <Button onClick={more}>Load more</Button>
        </div>
      )}
    </SettingGroup>
  );
}
