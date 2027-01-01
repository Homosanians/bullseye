import {
  Activity,
  CircleCheckBig,
  CircleDashed,
  Clapperboard,
  Film,
  HardDrive,
  House,
  KeyRound,
  Network,
  PowerOff,
  RefreshCw,
  ServerCrash,
  Signal,
  SignalMedium,
  SignalZero,
  Unplug,
  Video,
  VideoOff,
} from 'lucide-react';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { FilterSubscription, SubscriptionActivity } from '../../api/types';
import { IconTile, type IconTileTone } from '../../components/IconTile';
import { useSaveFailures } from '../../components/saveFailure';
import { SwitchRow } from '../../filters/SettingRows';
import { MAY_NOT_LEAVE } from '../../filters/SubscriptionForm';
import { NoDeviceHint } from '../../filters/NoDeviceHint';
import { refusalWords } from '../../filters/problems';
import { useNoDevice } from '../../filters/useNoDevice';
import {
  draftOf,
  goingOf,
  lastFiredText,
  valueText,
  type BoxTrigger,
  type NoticeRow,
  type RowGroup,
  type SubscriptionChange,
} from './notificationRows';
import tab from './notificationsTab.module.css';

/*
 * The rows of what can notify me, as Events › Notifications draws them (the
 * approved design), and the subscriptions and switches behind them: one implementation for that
 * tab and a camera's Notifications tab, so a row reads and switches alike in both.
 */

/** The box's own notices' tiles (approved): the only rows with an icon. */
/** One tone for every tile: the pictograms tell them apart. */
const BOX_TILES: Readonly<Record<BoxTrigger, { icon: typeof Video; tone: IconTileTone }>> = {
  camera_offline: { icon: VideoOff, tone: 'neutral' },
  camera_online: { icon: Video, tone: 'neutral' },
  recorder_unreachable: { icon: ServerCrash, tone: 'neutral' },
  bullseye_offline: { icon: PowerOff, tone: 'neutral' },
  storage_problem: { icon: HardDrive, tone: 'neutral' },
  camera_stream_down: { icon: SignalZero, tone: 'neutral' },
  camera_stream_down_ended: { icon: Signal, tone: 'neutral' },
  camera_stream_flapping: { icon: Activity, tone: 'neutral' },
  camera_stream_flapping_ended: { icon: SignalMedium, tone: 'neutral' },
  recording_degraded: { icon: Film, tone: 'neutral' },
  recording_degraded_ended: { icon: Clapperboard, tone: 'neutral' },
  recording_gaps: { icon: CircleDashed, tone: 'neutral' },
  recording_gaps_ended: { icon: CircleCheckBig, tone: 'neutral' },
  cameras_down_together: { icon: Unplug, tone: 'neutral' },
  cameras_down_together_ended: { icon: Network, tone: 'neutral' },
  mode_changed: { icon: House, tone: 'neutral' },
  update_ended: { icon: RefreshCw, tone: 'neutral' },
  access_token_expiring: { icon: KeyRound, tone: 'neutral' },
};

/**
 * My subscriptions and my notices per filter, read once and kept as the rows change them, and a
 * row's switch: on follows the filter's urgency, off leaves it; a refusal puts the row back and
 * says why on its switch. `save` writes one change of a subscription. A write replaces the whole
 * subscription, so a filter's writes go one after the other, each built on the newest one; those of
 * another filter do not wait for them.
 */
export function useMyNotices() {
  const api = useApi();
  const failures = useSaveFailures();
  const [mine, setMine] = useState<ReadonlyMap<string, FilterSubscription> | null>(null);
  const [activity, setActivity] = useState<ReadonlyMap<string, SubscriptionActivity>>(new Map());
  /** The newest subscriptions known, for a write that is sent later than it was asked for. */
  const newest = useRef<ReadonlyMap<string, FilterSubscription>>(new Map());
  /** Each filter's last write, whatever became of it. */
  const writes = useRef(new Map<string, Promise<unknown>>());
  const know = useCallback((next: ReadonlyMap<string, FilterSubscription>) => {
    newest.current = next;
    setMine(next);
  }, []);
  useEffect(() => {
    let live = true;
    api.listMySubscriptions().then(
      (list) => {
        if (live) know(new Map(list.map((one) => [one.filterId, one])));
      },
      () => {
        if (live) know(new Map());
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
  }, [api, know]);
  const put = (filterId: string, subscription: FilterSubscription | null) => {
    const next = new Map(newest.current);
    if (subscription === null) next.delete(filterId);
    else next.set(filterId, subscription);
    know(next);
  };
  const inTurn = (filterId: string, write: () => Promise<void>) => {
    const done = (writes.current.get(filterId) ?? Promise.resolve()).then(write);
    writes.current.set(
      filterId,
      done.catch(() => undefined),
    );
    return done;
  };

  const save = (filterId: string, change: SubscriptionChange) =>
    inTurn(filterId, async () => {
      const now = newest.current.get(filterId);
      // Switched off meanwhile: a write would switch it on again.
      if (now === undefined) return;
      put(filterId, await api.putMyFilterSubscription(filterId, draftOf(now, change(now))));
    });

  const flip = (row: NoticeRow, on: boolean) => {
    const id = row.filter.id;
    inTurn(id, async () => {
      if (on) put(id, await api.putMyFilterSubscription(id, { channels: null, nudge: 0 }));
      else {
        await api.leaveMyFilterSubscription(id);
        put(id, null);
      }
    }).then(
      () => {
        failures.succeed(id);
      },
      (failure: unknown) => {
        failures.fail(id, row.name, refusalWords(failure));
      },
    );
  };

  return { mine, activity, save, flip, failures };
}

/**
 * The groups of rows, each heading over one bordered list (`SwitchRow`'s list form): the box's
 * notices' icon tile, the name in plain words, the urgency (and an override's channels) under it,
 * when it last fired and the switch. `more` adds to the line under the name ("2 others
 * subscribed"); a press on the name opens the row (`onOpen`). Over them, once, that no device of
 * mine is set up while a row that is on goes by push, or with none on one turned on would, by its
 * filter's urgency: so the first switch pressed does not move. They are drawn once that is known, never pushed down by it.
 */
export function NoticeGroups({
  rows,
  groups,
  now,
  notices,
  onOpen,
  more,
}: {
  /** Every row, whatever a search leaves of the groups. */
  rows: readonly NoticeRow[];
  groups: readonly RowGroup[];
  now: number;
  notices: Pick<ReturnType<typeof useMyNotices>, 'flip' | 'failures'>;
  onOpen: (row: NoticeRow) => void;
  more?: (row: NoticeRow) => string | null;
}) {
  const { t } = useTranslation('core');
  const on = rows.filter((row) => row.subscription !== null);
  const push = useNoDevice((on.length > 0 ? on : rows).map(goingOf));
  if (rows.length === 0 || !push.known) return null;
  const drawn = groups.map((group) => (
    <div key={group.key} className={tab.group}>
      <h3 className={tab.groupTitle}>{group.label}</h3>
      <ul className={tab.list} aria-label={group.label}>
        {group.rows.map((row) => {
          const tile = row.box === null ? null : BOX_TILES[row.box];
          const subscription = row.subscription;
          const locked = subscription !== null && !subscription.mayLeave;
          const extra = more?.(row) ?? null;
          return (
            <li key={`${group.key}:${row.filter.id}`} className={tab.item}>
              <SwitchRow
                label={row.name}
                detail={
                  valueText(subscription, now) +
                  (locked ? `, ${t('notificationRows.setByAdmin')}` : '') +
                  (extra === null ? '' : `, ${extra}`)
                }
                meta={lastFiredText(row.activity?.lastAt, now)}
                leading={tile === null ? undefined : <IconTile icon={tile.icon} tone={tile.tone} />}
                quiet={subscription === null}
                checked={subscription !== null}
                disabled={locked}
                title={locked ? MAY_NOT_LEAVE : undefined}
                saveFailure={notices.failures.of(row.filter.id)}
                onOpen={() => {
                  onOpen(row);
                }}
                onChange={(on) => {
                  notices.flip(row, on);
                }}
              />
            </li>
          );
        })}
      </ul>
    </div>
  ));
  return (
    <>
      <NoDeviceHint lack={push.lack} />
      {drawn}
    </>
  );
}
