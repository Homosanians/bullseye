import { useMemo, useState, type ReactNode } from 'react';
import type { BoxEventModel, FeedShow } from '../../api/types';
import { EventGlyph, KindPictureBadge } from '../../events/EventGlyph';
import { EmptyState } from '../../components/EmptyState';
import { CloudOff } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useConnectionState } from '../../api/connection';
import { ToggleChip } from '../../components/ToggleChip';
import { kindLook } from '../../events/eventKinds';
import { kindLabelsInGroup } from '../../events/eventWords';
import { playFromMs, useEventLeadIn } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import screens from '../screens.module.css';
import type { EventMarks } from '../timeline/useEventMarks';
import type { ZoneClock } from '../zoneClock';
import { useLivePrefs } from './livePrefs';
import {
  alertsSince,
  alertTypeKey,
  alertTypesOf,
  countsArePartial,
  type AlertType,
} from './alertTypes';

/** How often today's span moves on: its end is now, its start the box's midnight. */
export const TODAY_TICK_MS = 60_000;

/** Today's Alerts of the grid, their types and the type chosen to filter them. */
export interface TodayAlerts {
  alerts: readonly BoxEventModel[];
  types: readonly AlertType[];
  /** The search stopped at its cap: each count is at least its number. */
  partial: boolean;
  /** The chosen type's key, or null for every type. */
  filter: string | null;
  /** Chooses a type, or every type again when it is the chosen one. */
  toggle: (key: string) => void;
  failed: boolean;
}

/**
 * Today's Alerts of the grid's cameras (`useGridEventMarks`, read once by the page) and the type
 * filter, held by the page: the chips are in the header's "⋯" and the strip is in the page.
 */
export function useTodayAlerts(marks: EventMarks, todayFromMs: number): TodayAlerts {
  const alerts = useMemo(() => alertsSince(marks.events, todayFromMs), [marks.events, todayFromMs]);
  const types = useMemo(() => alertTypesOf(alerts), [alerts]);
  const partial = countsArePartial(marks.events, marks.tooMany, todayFromMs);
  const [chosen, setChosen] = useState<string | null>(null);
  // A type that is gone (another day) no longer filters.
  const filter = chosen !== null && types.some((type) => type.key === chosen) ? chosen : null;
  return {
    alerts,
    types,
    partial,
    filter,
    toggle: (key) => {
      setChosen(filter === key ? null : key);
    },
    failed: marks.failed,
  };
}

/**
 * One chip per type of what the strip lists, with today's count, the most first. On a phone held
 * upright they are at the top of the header's "⋯"; a chip filters the strip to
 * its type. They are named for what the strip lists.
 */
export function AlertTypeChips({ show, today }: { show: FeedShow; today: TodayAlerts }) {
  return (
    <div className={screens.alertChips} role="group" aria-label={STRIP_WORDS[show].types}>
      {today.types.map((type) => (
        <AlertChip
          key={type.key}
          type={type}
          more={today.partial}
          pressed={today.filter === type.key}
          onPress={() => {
            today.toggle(type.key);
          }}
        />
      ))}
    </div>
  );
}

/**
 * What the strip calls what it lists. Alerts is no list a choice makes any more; the
 * feed's type still has it, for older addresses.
 */
const STRIP_WORDS: Record<FeedShow, { label: string; many: string; types: string }> = {
  alerts: { label: 'Alerts', many: 'alerts', types: 'Alert types' },
  detections: { label: 'Detections', many: 'detections', types: 'Detection types' },
  all: { label: 'Events', many: 'events', types: 'Event types' },
};

export interface PhoneAlertsProps {
  /** What the strip lists, as its chips chose: Detections by default. */
  show?: FeedShow;
  /** The saved filter chosen, by its name: the strip is named for it. */
  savedName?: string;
  /** The chips over the strip: All events, Detections and the user's saved filters. */
  picker?: ReactNode;
  today: TodayAlerts;
  nameOf: (cameraId: string) => string;
  clock: ZoneClock;
  /** A picture tapped: that camera at the event, as the grid timeline's "Play from here" does. */
  onOpen: (cameraId: string, atMs: number) => void;
}

/**
 * The top of the Live grid on a phone held upright: today's events of the list
 * its chips chose (Detections by default) as pictures in a row that scrolls sideways,
 * newest first, each with its time, filtered to the type chosen in the header's "⋯". A picture
 * opens its camera at the event. The pictures come through the app's one still loader. The strip
 * keeps its height from the first paint: the cameras under it never move.
 */
export function PhoneAlerts({
  show = 'detections',
  savedName,
  picker,
  today,
  nameOf,
  clock,
  onOpen,
}: PhoneAlertsProps) {
  const { alerts, filter } = today;
  const shown = filter === null ? alerts : alerts.filter((event) => alertTypeKey(event) === filter);
  const words = STRIP_WORDS[show];
  // A picture is named as its chip is: the kind, with the source where two sources share it.
  const kindWords = useMemo(() => kindLabelsInGroup(alerts), [alerts]);
  const { t } = useTranslation('core');
  const { reachable } = useConnectionState();

  return (
    <section className={screens.phoneAlerts} aria-label={`${savedName ?? words.label} today`}>
      {picker}
      {shown.length > 0 ? (
        <ul className={screens.alertStrip} aria-label={`Recent ${words.many}`}>
          {shown.map((event) => (
            <AlertPicture
              key={event.id}
              event={event}
              kindWords={kindWords.get(alertTypeKey(event))}
              cameraName={event.cameraId === null ? '' : nameOf(event.cameraId)}
              clock={clock}
              onOpen={onOpen}
            />
          ))}
        </ul>
      ) : today.failed && !reachable ? (
        // The box is away (the bar at the top says so): the strip's compact connection state.
        <EmptyState compact icon={CloudOff} className={screens.alertsEmpty}>
          {t('connection.unreachable')}
        </EmptyState>
      ) : today.failed ? (
        <p className={screens.alertsEmpty}>{`The ${words.many} could not be loaded.`}</p>
      ) : (
        // The strip keeps its height: the compact EmptyState fits the row of pictures.
        <EmptyState compact className={screens.alertsEmpty}>
          {savedName === undefined ? `No ${words.many} today` : `Nothing in ${savedName} today`}
        </EmptyState>
      )}
    </section>
  );
}

function AlertChip({
  type,
  more,
  pressed,
  onPress,
}: {
  type: AlertType;
  /** The search stopped at its cap: the count is at least this. */
  more: boolean;
  pressed: boolean;
  onPress: () => void;
}) {
  const count = `${String(type.count)}${more ? '+' : ''}`;
  return (
    <ToggleChip pressed={pressed} aria-label={`${type.label}, ${count} today`} onPress={onPress}>
      <EventGlyph look={kindLook(type.source, type.kind)} />
      <span>{type.label}</span>
      <span className={screens.alertChipCount}>{count}</span>
    </ToggleChip>
  );
}

function AlertPicture({
  event,
  kindWords,
  cameraName,
  clock,
  onOpen,
}: {
  event: BoxEventModel;
  /** The kind's words, as its chip says them; the kind's own when absent. */
  kindWords: string | undefined;
  cameraName: string;
  clock: ZoneClock;
  onOpen: (cameraId: string, atMs: number) => void;
}) {
  const still = useEventStill(event);
  const leadInMs = useEventLeadIn();
  const startMs = Date.parse(event.start);
  const time = clock.clock(startMs);
  const look = kindLook(event.source, event.kind);
  const cameraId = event.cameraId;
  // What a press does (View options, this browser): the camera at the event, or every camera.
  const [{ eventsOpenCamera }] = useLivePrefs();
  const does = eventsOpenCamera
    ? `Open ${cameraName} at this time`
    : 'Play every camera at this time';
  return (
    <li>
      <button
        type="button"
        className={screens.alertPicture}
        aria-label={`${kindWords ?? look.label}, ${cameraName}, ${time}. ${does}`}
        disabled={cameraId === null}
        onClick={() => {
          if (cameraId !== null) onOpen(cameraId, Math.round(playFromMs(startMs, leadInMs)));
        }}
      >
        {/* The kind on its picture, at the top left, as on the strip's. */}
        <span className={screens.alertPictureFrame}>
          <StillImage
            cameraName={cameraName}
            time={time}
            {...(still ? { still } : {})}
            timeChip={false}
            overlaid
            className={screens.alertStill}
          />
          <KindPictureBadge source={event.source} kind={event.kind} />
        </span>
        <time className={screens.alertTime} dateTime={event.start}>
          {time}
        </time>
      </button>
    </li>
  );
}
