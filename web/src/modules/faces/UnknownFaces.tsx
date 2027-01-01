import { Play } from 'lucide-react';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type {
  FaceGroupSplit,
  FaceIdentityRef,
  UnknownFaceGroup,
  UnknownFaceGroupSighting,
} from '../../api/types';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { Checkbox } from '../../components/Checkbox';
import { SavingFields } from '../../components/SavingFields';
import { cx } from '../../components/cx';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { LoadFailure } from '../../components/LoadFailure';
import { useSaveFailures } from '../../components/saveFailure';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { SidePanel } from '../../components/SidePanel';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { PHONE_QUERY, useMediaQuery, usePanelDocks } from '../../components/useMediaQuery';
import { KIND_ICONS } from '../../events/EventGlyph';
import { leadInOf, playFromMs } from '../../events/playFrom';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { describeError } from '../../screens/errors';
import { liveHref } from '../../screens/liveAddress';
import { dayHeading, dayKeyOf } from '../../screens/search/EventResults';
import { useCameraNames } from '../../screens/settings/useCameraNames';
import { ZoneClock } from '../../screens/zoneClock';
import { formatClock, formatDateTime, formatDateWords, useBoxTime } from '../../time/boxTime';
import { useFacesAccess } from './access';
import { FacePicture, reasonOf } from './parts';
import { FaceActions } from './corrections';
import { WhoIsThisButton } from './WhoIsThis';
import pageStyles from './facesPage.module.css';
import styles from './faces.module.css';

type Order = 'seen' | 'recent';
type Range = 'today' | '24h' | '7d' | '30d' | 'any';

const HOUR_MS = 3_600_000;
const DAY_MS = 24 * HOUR_MS;

/** The first instant of a time choice at `now`: today is the server's day; none for any time. */
function sinceOf(range: Range, now: number, zone: string): number {
  switch (range) {
    case 'today':
      return new ZoneClock(zone).startOfDay(now);
    case '24h':
      return now - DAY_MS;
    case '7d':
      return now - 7 * DAY_MS;
    case '30d':
      return now - 30 * DAY_MS;
    case 'any':
      return -Infinity;
  }
}

/** The zone days are counted in: the server's, else the browser's until the server answers. */
function useZone(): string {
  const { time } = useBoxTime();
  return time?.zone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
}

/** Where a group was seen: its camera's name, or how many cameras. */
function useWhere(): (group: UnknownFaceGroup) => string {
  const { t } = useTranslation('core');
  const names = useCameraNames(true);
  return (group) =>
    group.cameras.length === 1
      ? (names.get(group.cameras[0] ?? '') ?? group.cameras[0] ?? '')
      : t('faces.camerasCount', { count: group.cameras.length });
}

/**
 * One group of unknown faces in the grid (design-system/components.md › Unknown face groups): its
 * best face, square, with where it was seen at the top, how many times at the bottom right, and a
 * manager's Identify chip at the bottom left. A press on the face opens the group; the chip is
 * beside that press, never inside it. A group is never a person until named.
 */
function GroupTile({
  group,
  where,
  open,
  canName,
  onOpen,
  onNamed,
}: {
  group: UnknownFaceGroup;
  where: string;
  open: boolean;
  canName: boolean;
  onOpen: () => void;
  onNamed: () => void;
}) {
  const { t } = useTranslation('core');
  const sightings = t('faces.sightingsCount', { count: group.count });
  return (
    <li className={cx(styles.faceTile, open && styles.faceTileOpen)}>
      <button
        type="button"
        className={styles.faceTileButton}
        aria-label={t('faces.groupOpen', { sightings, where })}
        aria-pressed={open}
        onClick={onOpen}
      >
        <FacePicture
          className={styles.faceTileFace}
          url={group.cropUrl}
          who={t('faces.faceOn', { camera: where })}
          when={formatDateTime(group.lastAt)}
        />
        <span className={styles.faceTileWhere}>{where}</span>
        <span className={styles.faceTileCount}>{group.count}</span>
      </button>
      {canName && (
        <WhoIsThisButton
          look="onPicture"
          className={styles.faceTileWho}
          target={{ kind: 'group', id: group.id }}
          looksLike={group.linkedPerson ?? null}
          onDone={onNamed}
        />
      )}
    </li>
  );
}

/**
 * One sighting of an opened group: its tick, then a link that plays its moment, then a manager's
 * "⋯": Not <name> against the person the group looks like, and Move to…, which
 * names this one face as Identify does; once named it leaves the panel in place.
 */
function SightingRow({
  sighting,
  camera,
  picked,
  canSplit,
  person,
  onPick,
  onMoved,
}: {
  sighting: UnknownFaceGroupSighting;
  camera: string;
  picked: boolean;
  canSplit: boolean;
  /** Whom the group looks like: Not <name> is against them. */
  person: FaceIdentityRef | null;
  onPick: (on: boolean) => void;
  onMoved: () => void;
}) {
  const { t } = useTranslation('core');
  const { me } = usePermissions();
  const atMs = Date.parse(sighting.at);
  const time = formatDateTime(atMs);
  return (
    <li className={cx(styles.openedSighting, picked && styles.openedSightingPicked)}>
      {canSplit && (
        <Checkbox
          className={pageStyles.openedTick}
          label={<span className="sr-only">{t('faces.sightingTick', { camera, time })}</span>}
          checked={picked}
          onChange={(event) => {
            onPick(event.target.checked);
          }}
        />
      )}
      <a
        className={styles.openedPlay}
        href={liveHref(sighting.camera, playFromMs(atMs, leadInOf(me)))}
        aria-label={t('faces.playSighting', { camera, time })}
      >
        <FacePicture
          className={pageStyles.openedSightingFace}
          url={sighting.cropUrl}
          who={t('faces.faceOn', { camera })}
          when={time}
        />
        <span className={styles.what}>
          <span className={styles.who}>{formatClock(atMs)}</span>
          <span className={styles.meta}>{camera}</span>
        </span>
        <Icon icon={Play} size="sm" className={pageStyles.openedPlayIcon} />
      </a>
      {canSplit && (
        <FaceActions
          id={sighting.id}
          person={person}
          onChanged={(answer) => {
            // A move names the face: it leaves the group. Not <name> keeps it here, unknown.
            if (answer === undefined) onMoved();
          }}
        />
      )}
    </li>
  );
}

/**
 * A group opened: beside the grid from 1230 px (`usePanelDocks`), over
 * it below that, a bottom sheet on a phone. It says how many sightings, where and on which days,
 * and offers a manager's Identify for the whole group; then every sighting, newest first, by
 * day, each with its face, time and camera and a link that plays it. A manager ticks the faces
 * that are someone else and Split off moves them into a group of their own: the button is busy
 * while Bullseye answers and a refusal is marked on it, never a status line.
 */
function GroupPanel({
  group,
  where,
  canManage,
  onClose,
  onSplit,
  onNamed,
}: {
  group: UnknownFaceGroup;
  where: string;
  canManage: boolean;
  onClose: () => void;
  onSplit: (split: FaceGroupSplit) => void;
  onNamed: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const phone = useMediaQuery(PHONE_QUERY);
  const docks = usePanelDocks();
  const names = useCameraNames(true);
  const zone = useZone();
  const failures = useSaveFailures();
  const [shown, setShown] = useState<{
    key: string;
    items: UnknownFaceGroupSighting[];
    next: string | null;
    /** When the first page came: Today and Yesterday are said from then. */
    atMs: number;
  } | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  const [round, setRound] = useState(0);
  const [picked, setPicked] = useState<ReadonlySet<string>>(new Set());
  const [splitting, setSplitting] = useState(false);
  // A group split or named is asked again: its id or count changed.
  const key = `${group.id}|${String(group.count)}|${String(round)}`;

  useEffect(() => {
    let alive = true;
    api.listUnknownFaceGroupSightings(group.id).then(
      (page) => {
        if (!alive) return;
        setShown({ key, items: page.items, next: page.next, atMs: Date.now() });
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure(error);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, group.id, key]);

  const items = shown?.key === key ? shown.items : null;
  const next = shown?.key === key ? shown.next : null;
  const [asked, setAsked] = useState(key);
  if (asked !== key) {
    setAsked(key);
    setPicked(new Set());
  }

  async function more() {
    if (next === null || items === null) return;
    try {
      const page = await api.listUnknownFaceGroupSightings(group.id, { cursor: next });
      setShown((was) =>
        was === null ? was : { ...was, items: [...items, ...page.items], next: page.next },
      );
    } catch (error) {
      setFailure(error);
    }
  }

  async function split() {
    if (splitting || picked.size === 0) return;
    failures.succeed('split');
    setSplitting(true);
    try {
      const done = await api.splitFaceGroup(group.id, { sightingIds: [...picked] });
      setSplitting(false);
      onSplit(done);
    } catch (refused) {
      setSplitting(false);
      failures.fail('split', t('faces.splitOff', { count: picked.size }), reasonOf(refused));
    }
  }

  const first = formatDateWords(group.firstAt, { year: false });
  const last = formatDateWords(group.lastAt, { year: false });
  const days = first === last ? last : t('faces.seenSpan', { first, last });
  const now = shown?.atMs ?? 0;
  const byDay = new Map<string, { heading: string; rows: UnknownFaceGroupSighting[] }>();
  for (const sighting of items ?? []) {
    const atMs = Date.parse(sighting.at);
    const dayKey = dayKeyOf(atMs, zone);
    const day = byDay.get(dayKey);
    if (day) day.rows.push(sighting);
    else byDay.set(dayKey, { heading: dayHeading(atMs, now, zone), rows: [sighting] });
  }
  const title = t('faces.sightingsCount', { count: group.count });

  const body = (
    <div className={styles.openedBody}>
      {/* The face is the grid's tile and each sighting's: drawn once here, never again in the head (PR 548 review). */}
      <span className={styles.what}>
        <span className={styles.meta}>{t('faces.groupWhere', { where, days })}</span>
        {group.linkedPerson && (
          <span className={styles.meta}>
            {t('faces.groupLooksLike', { name: group.linkedPerson.name })}
          </span>
        )}
      </span>
      {canManage && (
        <WhoIsThisButton
          look="primary"
          target={{ kind: 'group', id: group.id }}
          looksLike={group.linkedPerson ?? null}
          onDone={onNamed}
        />
      )}
      {canManage && items !== null && (
        <div className={pageStyles.openedTools}>
          <span className={styles.meta}>{t('faces.splitHint')}</span>
          <Button
            variant="link"
            disabled={splitting}
            onClick={() => {
              // Every sighting but the group's best face, which keeps the group: a split never takes all of it.
              setPicked(
                new Set(items.filter((one) => one.cropUrl !== group.cropUrl).map((one) => one.id)),
              );
            }}
          >
            {t('faces.selectAll')}
          </Button>
        </div>
      )}
      {failure !== null && (
        <LoadFailure
          quiet={items !== null}
          error={failure}
          onRetry={() => {
            setFailure(null);
            setRound((was) => was + 1);
          }}
        >
          <ErrorAlert>{describeError(failure).title}</ErrorAlert>
        </LoadFailure>
      )}
      {items === null && failure === null && (
        <SkeletonGroup label={title}>
          <Skeleton shape="block" height={56} />
          <Skeleton shape="block" height={56} />
        </SkeletonGroup>
      )}
      <SavingFields busy={splitting}>
        {[...byDay.entries()].map(([dayKey, day]) => (
          <section key={dayKey} className={styles.openedDay} aria-label={day.heading}>
            <h3 className={styles.openedDayHeading}>{day.heading}</h3>
            <ul className={styles.openedSightings}>
              {day.rows.map((sighting) => (
                <SightingRow
                  key={sighting.id}
                  sighting={sighting}
                  camera={names.get(sighting.camera) ?? sighting.camera}
                  picked={picked.has(sighting.id)}
                  canSplit={canManage}
                  person={group.linkedPerson ?? null}
                  onMoved={() => {
                    setShown((was) =>
                      was === null
                        ? was
                        : { ...was, items: was.items.filter((one) => one.id !== sighting.id) },
                    );
                  }}
                  onPick={(on) => {
                    const after = new Set(picked);
                    if (on) after.add(sighting.id);
                    else after.delete(sighting.id);
                    setPicked(after);
                  }}
                />
              ))}
            </ul>
          </section>
        ))}
      </SavingFields>
      {next !== null && (
        <Button variant="text" className={pageStyles.more} onClick={() => void more()}>
          {t('faces.showMore')}
        </Button>
      )}
    </div>
  );

  // Every sighting of the group ticked: nothing would be left, so Split off waits and says why.
  const whole = picked.size > 0 && picked.size >= group.count;
  const footer = canManage ? (
    <div className={cx(styles.openedFoot, phone && pageStyles.openedSheetFoot)}>
      <span className={styles.meta}>
        {whole
          ? t('faces.leaveOne')
          : picked.size > 0
            ? t('faces.selectedCount', { count: picked.size })
            : null}
      </span>
      <Button
        disabled={picked.size === 0 || whole}
        busy={splitting}
        saveFailure={failures.of('split')}
        onClick={() => void split()}
      >
        {t('faces.splitOff', { count: picked.size })}
      </Button>
    </div>
  ) : undefined;

  if (phone) {
    return (
      <BottomSheet title={title} onClose={onClose}>
        <div className={pageStyles.openedSheet}>{body}</div>
        {footer}
      </BottomSheet>
    );
  }
  return (
    <SidePanel title={title} mode={docks ? 'docked' : 'modal'} onClose={onClose} footer={footer}>
      {body}
    </SidePanel>
  );
}

/**
 * The Unknown faces tab (the faces feature at view; manage names and splits): faces Bullseye saw
 * but could not name, grouped by likeness, as a grid of faces. Most seen or Most recent first, and
 * only the groups seen in the time chosen (Last 7 days at first). Only faces from cameras whose
 * recordings the user may watch are in a group (Bullseye decides). A group opens beside the grid
 * with every time it was seen. When Bullseye's bounds cut the groups short, a muted note says they
 * are the newest unknown faces.
 */
export function UnknownFaces() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const docks = usePanelDocks();
  const phone = useMediaQuery(PHONE_QUERY);
  const zone = useZone();
  const whereOf = useWhere();
  const [groups, setGroups] = useState<UnknownFaceGroup[] | null>(null);
  /** When the groups came: the time chosen is counted back from then. */
  const [loadedAt, setLoadedAt] = useState(0);
  const [truncated, setTruncated] = useState(false);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [round, setRound] = useState(0);
  const [order, setOrder] = useState<Order>('seen');
  const [range, setRange] = useState<Range>('7d');
  const [openId, setOpenId] = useState<string | null>(null);
  const changed = useCallback(() => {
    setRound((was) => was + 1);
  }, []);
  // A group named goes from the grid in place: the place in the grid stays.
  const named = useCallback((id: string) => {
    setGroups((was) => was && was.filter((group) => group.id !== id));
    setOpenId((was) => (was === id ? null : was));
  }, []);

  useEffect(() => {
    let alive = true;
    api.listUnknownFaceGroups().then(
      (found) => {
        if (!alive) return;
        setGroups(found.items);
        setLoadedAt(Date.now());
        setTruncated(found.truncated);
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure({ error });
      },
    );
    return () => {
      alive = false;
    };
  }, [api, round]);

  const shown = useMemo(() => {
    if (groups === null) return null;
    const since = sinceOf(range, loadedAt, zone);
    return groups
      .filter((group) => Date.parse(group.lastAt) >= since)
      .toSorted((a, b) =>
        order === 'seen'
          ? b.count - a.count || b.lastAt.localeCompare(a.lastAt)
          : b.lastAt.localeCompare(a.lastAt) || b.count - a.count,
      );
  }, [groups, loadedAt, order, range, zone]);
  const open = groups?.find((group) => group.id === openId) ?? null;

  return (
    <div
      className={cx(
        pageStyles.unknownView,
        open !== null && docks && !phone && pageStyles.unknownViewDocked,
      )}
    >
      <div className={pageStyles.unknownTools}>
        <SegmentedControl<Order>
          label={t('faces.groupOrder')}
          value={order}
          onChange={setOrder}
          options={[
            { value: 'seen', label: t('faces.mostSeen') },
            { value: 'recent', label: t('faces.mostRecent') },
          ]}
        />
        <Select
          label={t('faces.seenIn')}
          hideLabel
          value={range}
          onChange={(event) => {
            setRange(event.target.value as Range);
          }}
          options={[
            { value: 'today', label: t('faces.rangeToday') },
            { value: '24h', label: t('faces.range24h') },
            { value: '7d', label: t('faces.range7d') },
            { value: '30d', label: t('faces.range30d') },
            { value: 'any', label: t('faces.rangeAny') },
          ]}
        />
        <InfoTip about={t('faces.unknownTab')}>{t('faces.unknownKept')}</InfoTip>
      </div>
      {failure !== null && (
        <LoadFailure
          quiet={groups !== null && groups.length > 0}
          error={failure.error}
          onRetry={() => {
            setFailure(null);
            changed();
          }}
        >
          <ErrorAlert>{describeError(failure.error).title}</ErrorAlert>
        </LoadFailure>
      )}
      {groups === null && failure === null && (
        <SkeletonGroup label={t('faces.unknownTab')}>
          <Skeleton shape="block" height={168} />
        </SkeletonGroup>
      )}
      {groups !== null && groups.length === 0 && (
        <EmptyState icon={KIND_ICONS.face}>{t('faces.noUnknown')}</EmptyState>
      )}
      {shown !== null && groups !== null && groups.length > 0 && shown.length === 0 && (
        <EmptyState icon={KIND_ICONS.face}>{t('faces.noUnknownInRange')}</EmptyState>
      )}
      {shown !== null && shown.length > 0 && (
        <ul className={styles.faceGrid} aria-label={t('faces.unknownTab')}>
          {shown.map((group) => (
            <GroupTile
              key={group.id}
              group={group}
              where={whereOf(group)}
              open={group.id === openId}
              canName={canManage}
              onOpen={() => {
                setOpenId(group.id === openId ? null : group.id);
              }}
              onNamed={() => {
                named(group.id);
              }}
            />
          ))}
        </ul>
      )}
      {groups !== null && truncated && (
        <p className={pageStyles.hint}>{t('faces.unknownNewest')}</p>
      )}
      {open !== null && (
        <GroupPanel
          key={open.id}
          group={open}
          where={whereOf(open)}
          canManage={canManage}
          onClose={() => {
            setOpenId(null);
          }}
          onSplit={(done) => {
            setOpenId(done.groupId);
            changed();
          }}
          onNamed={() => {
            named(open.id);
          }}
        />
      )}
    </div>
  );
}
