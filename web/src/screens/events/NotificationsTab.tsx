import { useCallback, useEffect, useMemo, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { FilterSubscription, NoticeLogRow, SavedFilter, UserSummary } from '../../api/types';
import { Button } from '../../components/Button';
import { Select } from '../../components/Select';
import { SettingGroup } from '../../components/SettingRow';
import {
  CHANNEL_WORDS,
  LEVEL_WORDS,
  SubscriptionForm,
  subscriptionWords,
} from '../../filters/SubscriptionForm';
import { isSystemFilter, useFilters } from '../../filters/useFilters';
import { formatDateTime } from '../../time/boxTime';
import { filterHref } from './eventsAddress';
import styles from '../settings/notifications.module.css';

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
 * My subscriptions (Settings › Notifications): the system filters first (camera
 * offline and the rest), each on or off for me, then the subscriptions I have to my filters, each
 * editable in place. Every filter's own "Notify me" is on the Events page.
 */
export function MySubscriptionsCard() {
  const api = useApi();
  const filters = useFilters();
  const [mine, setMine] = useState<ReadonlyMap<string, FilterSubscription | null> | null>(null);
  const [failed, setFailed] = useState(false);
  const readable = useMemo(
    () => [
      ...filters.lists.system,
      ...filters.lists.builtIns,
      ...filters.lists.shown,
      ...filters.lists.hidden,
    ],
    [filters.lists],
  );
  const ids = readable
    .filter((filter) => filter.created !== '')
    .map((filter) => filter.id)
    .join(',');

  useEffect(() => {
    if (!filters.loaded) return;
    let live = true;
    // One read of every subscription of mine (E2 review: no call per filter).
    const list = ids === '' ? [] : ids.split(',');
    api.listMySubscriptions().then(
      (subscriptions) => {
        if (!live) return;
        const byFilter = new Map(subscriptions.map((one) => [one.filterId, one]));
        setMine(new Map(list.map((id) => [id, byFilter.get(id) ?? null])));
      },
      () => {
        if (live) setFailed(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, filters.loaded, ids]);

  const put = (id: string, subscription: FilterSubscription | null) => {
    setMine((was) => new Map([...(was ?? []), [id, subscription]]));
  };

  const system = filters.lists.system;
  const subscribed = readable.filter(
    (filter) => !isSystemFilter(filter) && (mine?.get(filter.id) ?? null) !== null,
  );

  return (
    <SettingGroup title="What notifies me">
      <p className={styles.subscriptionNote}>
        Every filter that notifies you, system ones first. Turn one on with its Notify, on the left
        of the Events tab; how notices reach you is in Settings › Notifications.
      </p>
      {failed && <p className={styles.subscriptionNote}>Your subscriptions could not be read.</p>}
      {mine === null && !failed && <p className={styles.subscriptionNote}>Loading…</p>}
      {mine !== null && (
        <>
          {system.length > 0 && (
            <>
              <h3 className={styles.subscriptionGroup}>System</h3>
              <ul className={styles.subscriptionList} aria-label="System notices">
                {system.map((filter) => (
                  <SubscriptionRow
                    key={filter.id}
                    filter={filter}
                    filterName={filter.name}
                    subscription={mine.get(filter.id) ?? null}
                    onSave={async (draft) => {
                      put(filter.id, await api.putMyFilterSubscription(filter.id, draft));
                    }}
                    onLeave={async () => {
                      await api.leaveMyFilterSubscription(filter.id);
                      put(filter.id, null);
                    }}
                  />
                ))}
              </ul>
            </>
          )}
          <h3 className={styles.subscriptionGroup}>My filters</h3>
          {subscribed.length === 0 ? (
            <p className={styles.subscriptionNote}>No filter notifies you yet.</p>
          ) : (
            <ul className={styles.subscriptionList} aria-label="My filters' subscriptions">
              {subscribed.map((filter) => (
                <SubscriptionRow
                  key={filter.id}
                  filter={filter}
                  filterName={filter.name}
                  subscription={mine.get(filter.id) ?? null}
                  onSave={async (draft) => {
                    put(filter.id, await api.putMyFilterSubscription(filter.id, draft));
                  }}
                  onLeave={async () => {
                    await api.leaveMyFilterSubscription(filter.id);
                    put(filter.id, null);
                  }}
                />
              ))}
            </ul>
          )}
        </>
      )}
    </SettingGroup>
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
      {all === null ? (
        <p className={styles.subscriptionNote}>Loading…</p>
      ) : (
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
