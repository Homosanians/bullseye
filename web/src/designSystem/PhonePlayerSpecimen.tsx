import {
  Calendar,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  ChevronUp,
  Crosshair,
  Ellipsis,
  House,
  Joystick,
  ListFilter,
  Maximize,
  Mic,
  Minus,
  Pause,
  Play,
  Plus,
  Target,
  User,
  Volume2,
  Car,
  ZoomIn,
  type LucideIcon,
} from 'lucide-react';
import type { ReactNode } from 'react';
import { Icon } from '../components/Icon';
import { ToggleChip } from '../components/ToggleChip';
import { DoDont } from './DoDont';
import s from './phonePlayerSpecimen.module.css';

/*
 * One camera on a phone held upright, v4 (live-timeline.md, "One camera is, top to bottom", the
 * fixed rows of live and Playback, the playhead that stands still and the PTZ panel; owner,
 * 2026-12-07 and 2026-12-08). A drawing at a phone's width of the layout and of the patterns it
 * removed. Sample picture, no camera's footage.
 */

const noop = () => undefined;

function Button({
  label,
  icon,
  text,
  pressed,
}: {
  label: string;
  icon?: LucideIcon;
  text?: string;
  pressed?: boolean;
}) {
  return (
    <button type="button" className={s.button} aria-label={label} aria-pressed={pressed}>
      {icon ? <Icon icon={icon} /> : text}
    </button>
  );
}

function Picture({ children }: { children?: ReactNode }) {
  return (
    <div className={s.picture} aria-label="Sample picture">
      <span className={`${s.osd} ${s.osdTime}`}>2026-12-07 14:32:05</span>
      <span className={`${s.osd} ${s.osdName}`}>CAM 01</span>
      {children}
    </div>
  );
}

/**
 * The fixed row. Live: the speaker, Hold to talk, PTZ, HQ and More. Playback: the speaker, the
 * steps, play/pause, the speed and More, Quality and PTZ in More. `holes`: the Playback row before
 * 2026-12-08, the live five with talk's and PTZ's slots left empty.
 */
function Row({
  playback = false,
  ptz = false,
  holes = false,
}: {
  playback?: boolean;
  ptz?: boolean;
  holes?: boolean;
}) {
  if (holes) {
    return (
      <div className={s.row} role="toolbar" aria-label="Controls">
        <Button label="Turn sound off" icon={Volume2} />
        <span className={s.hole} aria-hidden="true" />
        <span className={s.hole} aria-hidden="true" />
        <Button label="Quality, HQ" text="HQ" />
        <Button label="More" icon={Ellipsis} />
      </div>
    );
  }
  if (playback) {
    return (
      <div className={s.row} role="toolbar" aria-label="Controls">
        <Button label="Turn sound off" icon={Volume2} />
        <Button label="Back 10 seconds" text="−10s" />
        <Button label="Play" icon={Play} />
        <Button label="Forward 10 seconds" text="+10s" />
        <Button label="Playback speed, 1×" text="1×" />
        <Button label="More" icon={Ellipsis} />
      </div>
    );
  }
  return (
    <div className={s.row} role="toolbar" aria-label="Controls">
      <Button label="Turn sound off" icon={Volume2} />
      <Button label="Hold to talk" icon={Mic} />
      <Button label="PTZ" icon={Joystick} pressed={ptz} />
      <Button label="Quality, HQ" text="HQ" />
      <Button label="More" icon={Ellipsis} />
    </div>
  );
}

const LABELS = ['14:30', '14:15', '14:00', '13:45'];

/**
 * The head row of the standing scroller, above the tape (2026-12-08): All and the kinds as chips,
 * the filter, then the calendar, the one Live and the zoom.
 */
function Head({ playback }: { playback: boolean }) {
  return (
    <div className={s.head} role="toolbar" aria-label="Timeline">
      <ToggleChip pressed onPress={noop}>
        All
      </ToggleChip>
      <ToggleChip pressed={false} onPress={noop} aria-label="Person">
        <Icon icon={User} size="sm" />
      </ToggleChip>
      <Button label="Event marks" icon={ListFilter} />
      <span className={s.headEnd}>
        <Button label="Choose a day" icon={Calendar} />
        <ToggleChip pressed={!playback} onPress={noop}>
          Live
        </ToggleChip>
        <Button label="Zoom out" icon={Minus} />
        <Button label="Zoom in" icon={Plus} />
      </span>
    </div>
  );
}

/**
 * An event card beside the scale: the picture, and its words beside it. One button; the card the
 * playhead lies in is marked (`aria-current`).
 */
function Card({
  top,
  current = false,
  children,
}: {
  top: string;
  current?: boolean;
  children: ReactNode;
}) {
  return (
    <span className={s.card} style={{ top }} aria-current={current ? 'true' : undefined}>
      <span className={`${s.picture} ${s.cardPicture}`} />
      <span className={s.cardWords}>{children}</span>
    </span>
  );
}

function Scroller({
  playback = false,
  capsule = false,
  floating = false,
  bare = false,
}: {
  playback?: boolean;
  /** The Don't: the steps, play/pause and the speed laid on the tape. */
  capsule?: boolean;
  /** The Don't: LIVE, the zoom and the calendar over the tape, and a round Live over its foot. */
  floating?: boolean;
  /** The Don't: bare pictures, no words, too small to hit (before the cards). */
  bare?: boolean;
}) {
  return (
    <>
      {floating ? null : <Head playback={playback} />}
      <div className={s.lower} aria-label="Time">
        <span className={s.track} />
        {LABELS.map((at, i) => (
          <span key={at} className={s.label} style={{ top: `${32 + i * 22}%` }}>
            {at}
          </span>
        ))}
        <span className={s.mark} style={{ top: '52%' }}>
          <Icon icon={User} size="sm" />
        </span>
        <span className={s.mark} style={{ top: '78%' }}>
          3
        </span>
        {bare ? (
          <>
            <span className={`${s.picture} ${s.thumb}`} style={{ top: '52%' }} />
            <span className={`${s.picture} ${s.thumb}`} style={{ top: '78%' }}>
              <span className={s.more}>+2</span>
            </span>
          </>
        ) : (
          <>
            <Card top="52%" current={playback}>
              <span className={s.cardKind}>
                <Icon icon={User} size="sm" /> Person
              </span>
              <span className={s.cardLine}>{playback ? '14:21:32' : '14:28:10'}</span>
              <span className={s.cardLine}>12 s</span>
            </Card>
            <Card top="78%">
              <span className={s.cardKind}>
                <Icon icon={User} size="sm" />
                <Icon icon={Car} size="sm" /> 3 events
              </span>
              <span className={s.cardLine}>{playback ? '14:12:05' : '14:19:44'}</span>
            </Card>
          </>
        )}
        <span className={s.playhead} />
        <span className={s.playheadPill}>{playback ? '14:21:40' : '14:32:05'}</span>
        {capsule ? (
          // The capsule of 2026-12-07, on the tape: it lies over the event picture under it.
          <span className={s.capsule} style={{ top: '52%' }}>
            <Button label="Back 10 seconds" text="−10s" />
            <Button label="Play" icon={Play} />
            <Button label="Forward 10 seconds" text="+10s" />
            <Button label="Playback speed, 1×" text="1×" />
          </span>
        ) : null}
        {floating ? (
          // Before 2026-12-08: LIVE, the zoom and the calendar over the tape's top right, and a
          // round Live over its foot: two Live controls, and buttons over the pictures.
          <>
            <span className={`${s.corner} ${s.cornerTop}`}>
              <span className={s.live}>LIVE</span>
              <span className={s.tool}>
                <Button label="Zoom" icon={ZoomIn} />
              </span>
              <span className={s.tool}>
                <Button label="Choose a day" icon={Calendar} />
              </span>
            </span>
            <span className={`${s.corner} ${s.cornerBottom}`}>
              <span className={s.roundLive}>Live</span>
            </span>
          </>
        ) : null}
      </div>
    </>
  );
}

function PtzPanel() {
  return (
    <div className={s.lower} aria-label="PTZ">
      <div className={s.panel}>
        <div className={s.chips}>
          <ToggleChip pressed={false} onPress={noop}>
            <Icon icon={Crosshair} size="sm" /> Click to move
          </ToggleChip>
          <ToggleChip pressed={false} onPress={noop}>
            <Icon icon={Target} size="sm" /> Pick a target
          </ToggleChip>
        </div>
        <div className={s.padRow}>
          <span className={s.pad}>
            <span />
            <Icon icon={ChevronUp} />
            <span />
            <Icon icon={ChevronLeft} />
            <Icon icon={House} />
            <Icon icon={ChevronRight} />
            <span />
            <Icon icon={ChevronDown} />
            <span />
          </span>
          <span className={s.zoom}>
            <Button label="Zoom in" icon={Plus} />
            <Button label="Zoom out" icon={Minus} />
          </span>
        </div>
        <span className={s.section}>Presets</span>
        <div className={s.chips}>
          {['Gate', 'Drive', 'Street'].map((name, i) => (
            <span key={name} className={s.preset} aria-current={i === 1 ? 'true' : undefined}>
              <span className={s.slot}>{i + 1}</span>
              {name}
            </span>
          ))}
        </div>
      </div>
    </div>
  );
}

function Phone({ label, children }: { label: string; children: ReactNode }) {
  return (
    <figure className={s.phone} aria-label={label} style={{ margin: 0 }}>
      {children}
    </figure>
  );
}

/** The good one, live. */
function Live() {
  return (
    <Phone label="One camera live on a phone">
      <Picture />
      <Row />
      <Scroller />
    </Phone>
  );
}

/** Playback: its own row of six, nothing on the tape. */
function Playback() {
  return (
    <Phone label="One camera in Playback on a phone">
      <Picture />
      <Row playback />
      <Scroller playback />
    </Phone>
  );
}

/** The phone layout before 2026-12-07: boxes over the picture that cover the camera's words. */
function BoxesOverPicture() {
  return (
    <Phone label="Boxes over the picture">
      <Picture>
        <span className={s.overBox} style={{ top: 'var(--space-1)', left: 'var(--space-1)' }}>
          PTZ
        </span>
        <span className={s.overBox} style={{ bottom: 'var(--space-1)', left: 'var(--space-1)' }}>
          <Icon icon={Crosshair} size="sm" />
          <Icon icon={Target} size="sm" />
          <Icon icon={Minus} size="sm" />
          ━━━━
          <Icon icon={Plus} size="sm" />
        </span>
        <span className={s.overBox} style={{ bottom: 'var(--space-1)', right: 'var(--space-1)' }}>
          <Icon icon={Maximize} size="sm" />
        </span>
      </Picture>
      <Row ptz />
    </Phone>
  );
}

/** The row before 2026-12-07: it scrolled sideways, its end cut, its buttons moving with the mode. */
function RowThatScrolls() {
  return (
    <Phone label="A row that scrolls sideways">
      <Picture />
      <div className={`${s.row} ${s.rowScroll}`} role="toolbar" aria-label="Controls">
        <Button label="Back 10 seconds" text="−10s" />
        <Button label="Pause" icon={Pause} />
        <Button label="Forward 10 seconds" text="+10s" />
        <Button label="Playback speed, 1×" text="1×" />
        <Button label="Hold to talk" icon={Mic} />
        <Button label="Turn sound off" icon={Volume2} />
        <Button label="PTZ" icon={Joystick} pressed />
      </div>
    </Phone>
  );
}

/** A PTZ pad drawn over the picture. */
function PadOverPicture() {
  return (
    <Phone label="A PTZ pad over the picture">
      <Picture>
        <span className={s.overBox} style={{ top: '18%', left: '35%' }}>
          <Icon icon={ChevronLeft} />
          <Icon icon={ChevronUp} />
          <Icon icon={ChevronDown} />
          <Icon icon={ChevronRight} />
        </span>
      </Picture>
      <Row ptz />
      <Scroller />
    </Phone>
  );
}

/** The Playback row before 2026-12-08: live's five with talk and PTZ left as holes. */
function RowWithHoles() {
  return (
    <Phone label="A row with empty slots">
      <Picture />
      <Row holes />
      <Scroller playback />
    </Phone>
  );
}

/** The capsule of 2026-12-07: the steps, play/pause and the speed laid on the tape. */
function ControlsOverEventPicture() {
  return (
    <Phone label="Controls over an event picture">
      <Picture />
      <Row holes />
      <Scroller playback capsule />
    </Phone>
  );
}

/** Before 2026-12-08: LIVE, the zoom and the calendar floating over the tape, and a round Live. */
function FloatingOverTape() {
  return (
    <Phone label="Buttons floating over the tape">
      <Picture />
      <Row playback />
      <Scroller playback floating />
    </Phone>
  );
}

/** Before the cards (2026-12-09): bare pictures beside the scale, no words, too small to hit. */
function BarePictures() {
  return (
    <Phone label="Bare event pictures">
      <Picture />
      <Row playback />
      <Scroller playback bare />
    </Phone>
  );
}

/** One camera on a phone held upright, v4. */
export function PhonePlayerSpecimen() {
  return (
    <>
      <DoDont
        good={{
          example: <Live />,
          why: 'the picture clean, the camera’s own time and words in sight; live’s row of five under it (sound, talk, PTZ, HQ, More); the scroller in the rest, its head row above the tape, the time on its playhead.',
        }}
        bad={{
          example: <BoxesOverPicture />,
          why: 'a "PTZ" label, a zoom slider, a cluster of buttons and a Full screen chip over the picture cover the camera’s own time and words.',
        }}
      />
      <DoDont
        good={{
          example: <Playback />,
          why: 'Playback’s own row: sound, −10s, play/pause, +10s, the speed and More, every one there to press; Quality and PTZ are rows of More; nothing lies on the tape.',
        }}
        bad={{
          example: <RowWithHoles />,
          why: 'a row with empty slots: talk’s and PTZ’s places left blank in Playback look broken.',
        }}
      />
      <DoDont
        good={{
          example: <Playback />,
          why: 'the steps, play/pause and the speed in the row under the picture; the event pictures on the tape stay in sight.',
        }}
        bad={{
          example: <ControlsOverEventPicture />,
          why: 'controls laid over an event picture: a capsule on the playhead covers the picture the tape brings under it.',
        }}
      />
      <DoDont
        good={{
          example: <Playback />,
          why: 'one head row above the tape: All and the kinds, the filter, the day, one Live and the zoom; nothing over the pictures.',
        }}
        bad={{
          example: <FloatingOverTape />,
          why: 'two Live controls, a LIVE pill and a round Live button, and the zoom and the day floating over the tape’s pictures.',
        }}
      />
      <DoDont
        good={{
          example: <Playback />,
          why: 'each event a card beside the scale: its picture, then the kind, the time and how long it lasted; one tap anywhere on it plays the event; the card the playhead is in is marked; a crowd folds into one card with its count and kinds.',
        }}
        bad={{
          example: <BarePictures />,
          why: 'bare pictures with no words, too small to hit: which kind, when and how long are left to guess, and "+2" hides the rest.',
        }}
      />
      <DoDont
        good={{
          example: <Live />,
          why: 'a row that stands still: no control is cut at the edge.',
        }}
        bad={{
          example: <RowThatScrolls />,
          why: 'a row that scrolls sideways, its last control cut at the edge.',
        }}
      />
      <DoDont
        good={{
          example: (
            <Phone label="The PTZ panel in the scroller's place">
              <Picture />
              <Row ptz />
              <PtzPanel />
            </Phone>
          ),
          why: 'PTZ puts the pad, the zoom and every preset in the scroller’s place; pressed again, the scroller comes back.',
        }}
        bad={{
          example: <PadOverPicture />,
          why: 'a PTZ pad over the picture hides what the camera turns to.',
        }}
      />
    </>
  );
}
