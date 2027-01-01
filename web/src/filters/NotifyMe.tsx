import { Users } from 'lucide-react';
import { useCallback, useEffect, useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { FilterSubscription, NoticeLevel, UserSummary } from '../api/types';
import { Avatar } from '../components/Avatar';
import { Button } from '../components/Button';
import { CheckboxTree } from '../components/CheckboxTree';
import { EmptyState } from '../components/EmptyState';
import { SegmentedControl } from '../components/SegmentedControl';
import { SettingGroup, SettingRow, segmentedKind } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { useNow } from '../screens/useNow';
import { NoDeviceHint } from './NoDeviceHint';
import {
  NEW_NOTIFY,
  notifyDraftOf,
  sameNotify,
  subscriptionDraftOf,
  tellingOf,
  type NotifyDraft,
  type Telling,
} from './notifyDraft';
import { errorsByPath, fieldErrorsOf } from './problems';
import { SubscriptionFields } from './SubscriptionFields';
import { useNoDevice } from './useNoDevice';
import styles from './filters.module.css';

/** What a subscription an administrator gives starts as: the filter's urgency, by each user's Settings. */
const STARTS_AS = { channels: null };
const ALL_USERS = 'all-users';

/** A refused write of Then: thrown by `save`, with the 422s already at their fields. */
export class ThenRefused extends Error {}

interface NotifyHeld {
  key: string;
  on: boolean;
  draft: NotifyDraft;
}
interface OthersHeld {
  key: string;
  /** The switch: on with no one chosen yet is still off on the box. */
  on: boolean;
  everyone: boolean;
  chosen: readonly string[];
}

/** My subscription to the filter, read once per filter; none for a filter not on the box yet. */
function useMySubscription(filterId: string | null, made: string | null) {
  const api = useApi();
  const [read, setRead] = useState<{
    id: string;
    subscription: FilterSubscription | null;
    urgency: NoticeLevel;
  } | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    if (filterId === null) return;
    let live = true;
    api.readMyFilterSubscription(filterId).then(
      ({ subscription, urgency }) => {
        if (live) setRead({ id: filterId, subscription, urgency });
      },
      () => {
        if (live) setFailed(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, filterId]);
  const loaded = filterId === null || read?.id === filterId;
  return {
    loaded,
    failed,
    // One just made has none but what was written to it from here.
    subscription: read !== null && read.id === (filterId ?? made) ? read.subscription : null,
    /** The filter's urgency: normal for a filter not on the box yet. */
    urgency: (filterId !== null && read?.id === filterId ? read.urgency : null) ?? 'normal',
    set: (id: string, subscription: FilterSubscription | null) => {
      setRead((was) => ({
        id,
        subscription,
        urgency: subscription?.urgency ?? (was?.id === id ? was.urgency : 'normal'),
      }));
    },
    /** The filter's urgency as an administrator just set it (saved at once, for everyone). */
    setUrgency: (id: string, urgency: NoticeLevel) => {
      setRead((was) => (was?.id === id ? { ...was, urgency } : was));
    },
  };
}

/** The other users and who of them the filter notifies (an administrator's, on a public filter). */
function useAudience(filterId: string | null, made: string | null, enabled: boolean) {
  const id = filterId ?? made;
  const api = useApi();
  const { me } = usePermissions();
  const [read, setRead] = useState<{
    id: string | null;
    users: readonly UserSummary[];
    theirs: readonly FilterSubscription[];
    everyone: boolean;
  } | null>(null);
  const [round, setRound] = useState(0);
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    void Promise.all([
      api.listUsers(),
      id === null ? Promise.resolve([]) : api.listSubscriptions({ filter: id }),
      id === null ? Promise.resolve({ audience: 'chosen' as const }) : api.getFilterAudience(id),
    ]).then(
      ([list, subscriptions, audience]) => {
        if (!live) return;
        setRead({
          id,
          users: list.filter((user) => user.id !== me?.id),
          theirs: subscriptions.filter((one) => one.userId !== me?.id),
          everyone: audience.audience === 'everyone',
        });
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, id, me?.id, enabled, round]);
  // As it stood before it was made, until that is read: nobody.
  const current = read?.id === id || (read?.id === null && filterId === null) ? read : null;
  return {
    loaded: current !== null,
    users: current?.users ?? [],
    theirs: current?.theirs ?? [],
    everyone: current?.everyone ?? false,
    reload: useCallback(() => {
      setRound((was) => was + 1);
    }, []),
  };
}

/**
 * Then's state (one Save): my subscription and, for an administrator on a
 * public filter, who else it notifies, held as drafts beside the conditions until the editor's
 * Save writes them after the filter (`save`).
 */
export function useThen({
  filterId,
  made = null,
  others,
  startsOn = false,
  onEdit,
}: {
  filterId: string | null;
  /** A new filter that is made already, while its editor goes on with the draft: what is written is its. */
  made?: string | null;
  others: boolean;
  /** A new filter's Notify me is on from the start: held like a change of mine, so Save writes it. */
  startsOn?: boolean;
  /** Told of every change the person makes. */
  onEdit: () => void;
}) {
  const api = useApi();
  const { me } = usePermissions();
  const mine = useMySubscription(filterId, made);
  const audience = useAudience(filterId, made, others);
  // A pause ends, and one chosen for some hours counts from the save: by the minute is enough.
  const now = useNow(60_000);
  const [errors, setErrors] = useState<Record<string, string>>({});

  // What the person changed stays over what is read anew: only another filter starts afresh.
  const notifyKey = filterId ?? '';
  const notifyBase: NotifyHeld = {
    key: notifyKey,
    on: mine.subscription !== null,
    draft: notifyDraftOf(mine.subscription),
  };
  const started: NotifyHeld | null = startsOn
    ? { key: notifyKey, on: true, draft: NEW_NOTIFY }
    : null;
  const [notifyHeld, setNotifyHeld] = useState(started);
  const notify = notifyHeld?.key === notifyKey ? notifyHeld : notifyBase;
  const push = useNoDevice(notify.on ? [{ draft: notify.draft, urgency: mine.urgency }] : [], {
    always: true,
  });
  const notifyDirty =
    mine.loaded &&
    (notify.on !== notifyBase.on || (notify.on && !sameNotify(notify.draft, notifyBase.draft)));

  // A new filter that starts with Notify me on: only what the person changed since is a change.
  const notifyTouched =
    started === null ? notifyDirty : !notify.on || !sameNotify(notify.draft, started.draft);

  const subscribed = audience.theirs.map((one) => one.userId).sort();
  const othersKey = filterId ?? '';
  const othersBase: OthersHeld = {
    key: othersKey,
    on: audience.everyone || subscribed.length > 0,
    everyone: audience.everyone,
    chosen: subscribed,
  };
  const [othersHeld, setOthersHeld] = useState<OthersHeld | null>(null);
  const held = othersHeld?.key === othersKey ? othersHeld : othersBase;
  // What the box would hold: off is no one, everyone stored as such, else the people chosen.
  const othersNow = held.on ? held : { ...held, everyone: false, chosen: [] };
  const othersDirty =
    others &&
    audience.loaded &&
    (othersNow.everyone !== othersBase.everyone ||
      (!othersNow.everyone &&
        [...othersNow.chosen].sort().join(',') !== othersBase.chosen.join(',')));

  const discard = () => {
    setNotifyHeld(started);
    setOthersHeld(null);
    setErrors({});
  };

  /** Writes what changed, after the filter (`id`: a new filter's, once made). */
  const save = async (id: string) => {
    setErrors({});
    if (notifyDirty) {
      try {
        if (notify.on) {
          const kept = await api.putMyFilterSubscription(
            id,
            subscriptionDraftOf(notify.draft, mine.subscription?.pausedUntil ?? null),
          );
          mine.set(id, kept);
        } else {
          await api.leaveMyFilterSubscription(id);
          mine.set(id, null);
        }
        // But for a change made meanwhile. A new filter's editor goes on with what it holds.
        if (filterId !== null) setNotifyHeld((latest) => (latest === notifyHeld ? null : latest));
      } catch (failure) {
        const fields = fieldErrorsOf(failure);
        if (fields.length > 0) {
          setErrors(errorsByPath(fields));
          throw new ThenRefused('The notification settings were refused.');
        }
        throw failure;
      }
    }
    if (othersDirty) {
      if (othersNow.everyone) {
        // Everyone: stored on the box, so people added later are notified too.
        await api.setFilterAudience(id, { audience: 'everyone', ...STARTS_AS });
      } else {
        if (othersBase.everyone) await api.setFilterAudience(id, { audience: 'chosen' });
        const chosen = new Set(othersNow.chosen);
        for (const user of audience.users) {
          const had = audience.theirs.find((one) => one.userId === user.id);
          if (chosen.has(user.id) && !had)
            await api.putSubscription({ userId: user.id, filterId: id, ...STARTS_AS });
          // Only what an admin set is taken back here; a user's own stays theirs.
          if (!chosen.has(user.id) && had?.setBy === 'admin') await api.deleteSubscription(had.id);
        }
      }
      if (filterId !== null) setOthersHeld((latest) => (latest === othersHeld ? null : latest));
      audience.reload();
    }
  };

  const told: Telling | null = mine.failed
    ? null
    : !notify.on
      ? 'off'
      : push.delivery === null
        ? null
        : tellingOf(
            {
              draft: notify.draft,
              pausedUntil: mine.subscription?.pausedUntil ?? null,
              urgency: mine.urgency,
              delivery: push.delivery,
              noDevice: push.none || push.refused,
            },
            now,
          );
  // What Save would make of it; null while that is read, or where it could not be: by push alone,
  // with my devices refused, nobody knows.
  const telling = push.refused && told === 'noDevice' ? null : told;

  return {
    me,
    mine,
    delivery: push.delivery,
    /** What comes to me of its matches, and whether that is read (or refused). */
    telling: {
      tells: telling,
      read: mine.failed || (mine.loaded && (!notify.on || (push.deliveryRead && push.known))),
    },
    /** Notify me as it stands goes by push, and no device of mine is set up (`NoDeviceHint`). */
    lack: push.lack,
    /** All that Notify me's card shows is read or refused, so that it is drawn once and whole. */
    settled: (mine.loaded || mine.failed) && push.deliveryRead && push.known,
    notify,
    setNotify: (next: Omit<NotifyHeld, 'key'>) => {
      onEdit();
      setNotifyHeld({ key: notifyKey, ...next });
    },
    audience,
    others: held,
    setOthers: (next: Omit<OthersHeld, 'key'>) => {
      onEdit();
      setOthersHeld({ key: othersKey, ...next });
    },
    errors,
    dirty: notifyDirty || othersDirty,
    /** The same, without what a new filter starts with. */
    touched: notifyTouched || othersDirty,
    discard,
    save,
  };
}

export type ThenState = ReturnType<typeof useThen>;

/**
 * "Notify me": a card, its switch on the title line; on, its settings as rows
 * under it. One an administrator set says so, and may be left only when its policy allows.
 */
export function NotifyMeGroup({
  then,
  lists,
  names,
  onLeave,
}: {
  then: ThenState;
  /** The filter asks for lists, whose matches keep their list's break. */
  lists: boolean;
  /** The filter asks for names, each with a break of its own. */
  names: boolean;
  /** Opens another page, after a question while the filter has changes. */
  onLeave: (go: () => void) => void;
}) {
  const { t } = useTranslation('core');
  const { mine, notify } = then;
  if (!then.settled) return null;
  const subscription = mine.subscription;
  const locked = subscription !== null && !subscription.mayLeave;
  return (
    <SettingGroup
      title={t('filters.notify.me')}
      description={
        mine.failed
          ? t('filters.notify.readFailed')
          : subscription?.setBy === 'admin'
            ? locked
              ? t('filters.notify.mayNotLeave')
              : t('filters.notify.setByAdmin')
            : undefined
      }
      action={
        <Switch
          label={t('filters.notify.me')}
          hideLabel
          checked={notify.on}
          disabled={mine.failed || (locked && notify.on)}
          onChange={(on) => {
            then.setNotify({ on, draft: notify.on || !on ? notify.draft : NEW_NOTIFY });
          }}
        />
      }
    >
      <NoDeviceHint lack={then.lack} onLeave={onLeave} className={styles.filtersHint} />
      {notify.on && (
        <SubscriptionFields
          draft={notify.draft}
          urgency={mine.urgency}
          mayGoQuieter={subscription?.policy !== 'mandatory'}
          lists={lists}
          names={names}
          delivery={then.delivery}
          onChange={(draft) => {
            then.setNotify({ on: true, draft });
          }}
          pausedUntil={subscription?.pausedUntil ?? null}
          errors={then.errors}
        />
      )}
    </SettingGroup>
  );
}

/**
 * "Notify others" (an administrator's, on a public filter): a card, its switch on the title line;
 * on, everyone (people added later included) or chosen people, shown as their avatars with Edit.
 * Each is a subscription set by admin, `may_leave`.
 */
export function NotifyOthersGroup({ then }: { then: ThenState }) {
  const { t } = useTranslation('core');
  const { audience, others } = then;
  const listId = useId();
  const [editing, setEditing] = useState(false);
  if (!audience.loaded) return null;
  const on = others.on;
  const chosen = new Set(others.chosen);
  const whoOptions = [
    { value: 'everyone' as const, label: t('filters.others.everyone') },
    { value: 'chosen' as const, label: t('filters.others.chosen') },
  ];
  const people = audience.users.filter((user) => chosen.has(user.id));
  return (
    <SettingGroup
      title={t('filters.others.title')}
      action={
        audience.users.length > 0 ? (
          <Switch
            label={t('filters.others.title')}
            hideLabel
            checked={on}
            onChange={(next) => {
              then.setOthers(
                next
                  ? { on: true, everyone: true, chosen: [] }
                  : { on: false, everyone: false, chosen: [] },
              );
            }}
          />
        ) : undefined
      }
    >
      {audience.users.length === 0 && (
        <EmptyState compact icon={Users}>
          {t('filters.others.noUsers')}
        </EmptyState>
      )}
      {on && (
        <SettingRow
          {...segmentedKind(whoOptions, others.everyone ? 'everyone' : 'chosen')}
          label={t('filters.others.who')}
          labelFor="group"
          note={t('filters.others.setByAdmin')}
        >
          {(ids) => (
            <SegmentedControl<'everyone' | 'chosen'>
              label={t('filters.others.who')}
              describedBy={ids.describedBy}
              options={whoOptions}
              value={others.everyone ? 'everyone' : 'chosen'}
              onChange={(next) => {
                then.setOthers({
                  on: true,
                  everyone: next === 'everyone',
                  chosen: next === 'everyone' ? [] : others.chosen,
                });
              }}
            />
          )}
        </SettingRow>
      )}
      {on && !others.everyone && (
        <SettingRow label={t('filters.others.people')} labelFor="group">
          <span className={styles.filtersPeople}>
            {people.length > 0 && (
              <span
                className={styles.filtersAvatars}
                aria-label={people.map((user) => user.name).join(', ')}
                role="img"
              >
                {people.slice(0, 5).map((user) => (
                  <Avatar key={user.id} name={user.name} size="sm" />
                ))}
                {people.length > 5 && (
                  <span className={styles.filtersAvatarsMore}>
                    {t('filters.others.more', { count: people.length - 5 })}
                  </span>
                )}
              </span>
            )}
            {people.length === 0 && (
              <span className={styles.filtersMuted}>{t('filters.others.noOneChosen')}</span>
            )}
            <Button
              variant="link"
              aria-expanded={editing}
              aria-controls={editing ? listId : undefined}
              onClick={() => {
                setEditing((was) => !was);
              }}
            >
              {t('filters.others.edit')}
            </Button>
          </span>
        </SettingRow>
      )}
      {on && !others.everyone && editing && (
        // Under the row, in the card: the people to tick (a list in place, never a second layer).
        <div id={listId} className={styles.filtersPeopleList}>
          <CheckboxTree
            label={t('filters.others.whoIsNotified')}
            tickParents
            items={[
              {
                id: ALL_USERS,
                label: t('filters.others.allPeople'),
                fold: 'open',
                children: audience.users.map((user) => ({ id: user.id, label: user.name })),
              },
            ]}
            checked={chosen}
            onChange={(next) => {
              then.setOthers({
                on: true,
                everyone: false,
                chosen: audience.users.map((user) => user.id).filter((id) => next.has(id)),
              });
            }}
          />
        </div>
      )}
    </SettingGroup>
  );
}
