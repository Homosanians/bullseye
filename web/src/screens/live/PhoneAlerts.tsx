import { useMemo, useState } from 'react';
import type { BoxEventModel } from '../../api/types';
import { TopBarSlot } from '../../components/TopBarSlots';
import { EventGlyph } from '../../events/EventGlyph';
import { kindLook } from '../../events/eventKinds';
import { playFromMs } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import screens from '../screens.module.css';
import type { EventMarks } from '../timeline/useEventMarks';
import type { ZoneClock } from '../zoneClock';
import {
  alertsSince,
  alertTypeKey,
  alertTypesOf,
  countsArePartial,
  type AlertType,
} from './alertTypes';

export interface PhoneAlertsProps {
  /**
   * The Alerts of the grid's cameras (`useGridEventMarks`), read once by the page over today and
   * whatever the docked timeline shows: the same reading draws the timeline's marks.
   */
  marks: EventMarks;
  /** The box zone's midnight today: the Alerts counted and shown begin at it. */
  todayFromMs: number;
  nameOf: (cameraId: string) => string;
  clock: ZoneClock;
  /** A picture tapped: that camera at the event, as the grid timeline's "Play from here" does. */
  onOpen: (cameraId: string, atMs: number) => void;
}

/** How often today's span moves on: its end is now, its start the box's midnight. */
export const TODAY_TICK_MS = 60_000;

/**
 * The top of the Live grid on a phone held upright: one chip per Alert type
 * with today's count, then today's Alerts as pictures in a row that scrolls sideways, newest
 * first, each with its time. A chip filters the row to its type; a picture opens its camera at
 * the event. The Alerts are the grid timeline's (`useGridEventMarks`, the types each camera
 * counts) and the pictures come through the app's one still loader.
 */
export function PhoneAlerts({ marks, todayFromMs, nameOf, clock, onOpen }: PhoneAlertsProps) {
  const alerts = useMemo(() => alertsSince(marks.events, todayFromMs), [marks.events, todayFromMs]);
  const types = useMemo(() => alertTypesOf(alerts), [alerts]);
  const partial = countsArePartial(marks.events, marks.tooMany, todayFromMs);
  const [chosen, setChosen] = useState<string | null>(null);
  // A type that is gone (another day) no longer filters.
  const filter = chosen !== null && types.some((type) => type.key === chosen) ? chosen : null;
  const shown = filter === null ? alerts : alerts.filter((event) => alertTypeKey(event) === filter);

  return (
    <section className={screens.phoneAlerts} aria-label="Alerts today">
      {/*
        The chips stand in the top bar, in the title's place (their row took the
        cameras' room). With no Alert yet the title stays. The strip keeps its height from the
        first paint: the cameras under it never move.
      */}
      {types.length > 0 && (
        <TopBarSlot at="start" replaceTitle>
          <div className={screens.alertChips} role="group" aria-label="Alert types">
            {types.map((type) => (
              <AlertChip
                key={type.key}
                type={type}
                more={partial}
                pressed={filter === type.key}
                onPress={() => {
                  setChosen(filter === type.key ? null : type.key);
                }}
              />
            ))}
          </div>
        </TopBarSlot>
      )}
      {shown.length > 0 ? (
        <ul className={screens.alertStrip} aria-label="Recent alerts">
          {shown.map((event) => (
            <AlertPicture
              key={event.id}
              event={event}
              cameraName={event.cameraId === null ? '' : nameOf(event.cameraId)}
              clock={clock}
              onOpen={onOpen}
            />
          ))}
        </ul>
      ) : (
        <p className={screens.alertsEmpty}>
          {marks.failed ? 'The alerts could not be loaded.' : 'No alerts today.'}
        </p>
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
    <button
      type="button"
      className={screens.alertChip}
      aria-pressed={pressed}
      aria-label={`${type.label}, ${count} today`}
      onClick={onPress}
    >
      <EventGlyph look={kindLook(type.source, type.kind)} />
      <span>{type.label}</span>
      <span className={screens.alertChipCount}>{count}</span>
    </button>
  );
}

function AlertPicture({
  event,
  cameraName,
  clock,
  onOpen,
}: {
  event: BoxEventModel;
  cameraName: string;
  clock: ZoneClock;
  onOpen: (cameraId: string, atMs: number) => void;
}) {
  const still = useEventStill(event);
  const startMs = Date.parse(event.start);
  const time = clock.clock(startMs);
  const look = kindLook(event.source, event.kind);
  const cameraId = event.cameraId;
  return (
    <li>
      <button
        type="button"
        className={screens.alertPicture}
        aria-label={`${look.label}, ${cameraName}, ${time}. Open ${cameraName} at this time`}
        disabled={cameraId === null}
        onClick={() => {
          if (cameraId !== null) onOpen(cameraId, Math.round(playFromMs(startMs)));
        }}
      >
        <StillImage
          cameraName={cameraName}
          time={time}
          {...(still ? { still } : {})}
          className={screens.alertStill}
        />
        <time className={screens.alertTime} dateTime={event.start}>
          {time}
        </time>
      </button>
    </li>
  );
}
