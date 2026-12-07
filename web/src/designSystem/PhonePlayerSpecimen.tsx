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
  Maximize,
  Mic,
  Minus,
  Pause,
  Play,
  Plus,
  Target,
  User,
  Volume2,
  ZoomIn,
  type LucideIcon,
} from 'lucide-react';
import type { ReactNode } from 'react';
import { Icon } from '../components/Icon';
import { StatusDot } from '../components/StatusDot';
import { ToggleChip } from '../components/ToggleChip';
import { DoDont } from './DoDont';
import s from './phonePlayerSpecimen.module.css';

/*
 * One camera on a phone held upright, v4 (live-timeline.md, "One camera is, top to bottom", the
 * fixed row, the playhead that stands still and the PTZ panel). A drawing at a
 * phone's width of the layout and of the patterns it removed. Sample picture, no camera's footage.
 */

const noop = () => undefined;

function Button({
  label,
  icon,
  text,
  pressed,
  empty,
  mark,
}: {
  label: string;
  icon?: LucideIcon;
  text?: string;
  pressed?: boolean;
  empty?: boolean;
  mark?: boolean;
}) {
  return (
    <button
      type="button"
      className={s.button}
      aria-label={empty ? undefined : label}
      aria-hidden={empty ? true : undefined}
      tabIndex={empty ? -1 : undefined}
      aria-pressed={pressed}
      data-empty={empty ? '' : undefined}
    >
      {icon ? <Icon icon={icon} /> : text}
      {mark ? <StatusDot tone="warning" className={s.buttonMark} /> : null}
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

/** The fixed row: the same five slots live and in Playback; talk's slot empty in Playback. */
function Row({ playback = false, ptz = false }: { playback?: boolean; ptz?: boolean }) {
  return (
    <div className={s.row} role="toolbar" aria-label="Controls">
      <Button label="Turn sound off" icon={Volume2} />
      <Button label="Hold to talk" icon={Mic} empty={playback} />
      <Button label="PTZ" icon={Joystick} pressed={ptz} />
      <Button label="Quality, HQ" text="HQ" />
      <Button label="More" icon={Ellipsis} />
    </div>
  );
}

const LABELS = ['14:30', '14:15', '14:00', '13:45'];

function Scroller({ playback = false }: { playback?: boolean }) {
  return (
    <div className={s.lower} aria-label="Timeline">
      <span className={s.track} />
      {LABELS.map((at, i) => (
        <span key={at} className={s.label} style={{ top: `${32 + i * 22}%` }}>
          {at}
        </span>
      ))}
      <span className={s.mark} style={{ top: '52%' }}>
        <Icon icon={User} size="sm" />
      </span>
      <span className={`${s.picture} ${s.thumb}`} style={{ top: '52%' }} />
      <span className={s.playhead} />
      <span className={s.playheadPill}>{playback ? '14:21:40' : '14:32:05'}</span>
      <span className={s.capsule}>
        <Button label="Back 10 seconds" text="−10s" />
        <Button label={playback ? 'Play' : 'Pause'} icon={playback ? Play : Pause} />
        {playback ? <Button label="Forward 10 seconds" text="+10s" /> : null}
        {playback ? <Button label="Playback speed, 1×" text="1×" /> : null}
      </span>
      <span className={`${s.corner} ${s.cornerBottom}`}>
        <span className={s.tool}>
          <Button label="Timeline zoom" icon={ZoomIn} />
        </span>
        <span className={s.tool}>
          <Button label="Day" icon={Calendar} />
        </span>
      </span>
    </div>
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

/** The same row in Playback, talk's slot kept empty; the capsule gains forward and the speed. */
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

/** One camera on a phone held upright, v4. */
export function PhonePlayerSpecimen() {
  return (
    <>
      <DoDont
        good={{
          example: <Live />,
          why: 'the picture clean, the camera’s own time and words in sight; one row of five under it; the scroller in the rest, the time, play/pause and −10s together on its playhead.',
        }}
        bad={{
          example: <BoxesOverPicture />,
          why: 'a "PTZ" label, a zoom slider, a cluster of buttons and a Full screen chip over the picture cover the camera’s own time and words.',
        }}
      />
      <DoDont
        good={{
          example: <Playback />,
          why: 'in Playback the row stands still, talk’s slot kept empty, and the capsule on the playhead gains +10s and the speed.',
        }}
        bad={{
          example: <RowThatScrolls />,
          why: 'a row that scrolls sideways, its last control cut at the edge, its buttons moving between live and Playback.',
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
