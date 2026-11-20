import {
  Activity,
  Ellipsis,
  Joystick,
  Layers2,
  Maximize,
  Mic,
  Pause,
  Settings,
  VolumeX,
} from 'lucide-react';
import { Icon } from '../components/Icon';
import { StatusDot } from '../components/StatusDot';
import {
  fallbackShort,
  fallbackWhy,
  QualitySwitch,
  type StageQuality,
} from '../screens/StageControls';
import { StageRow } from '../screens/StageRow';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';

/*
 * One camera's bar on a phone held upright (live-timeline.md,
 * The row of controls): every control in one row that scrolls sideways, its right edge fading while
 * more is hidden, a stream that fell back marked on LQ/HQ itself and its reason over the picture;
 * beside the "⋯" tray it replaced. Drawn at a phone's width, 360 px.
 */

const noop = () => undefined;
const REASON = "Main stream couldn't start. Showing the sub stream.";
const QUALITY: StageQuality = {
  value: 'main',
  onChange: noop,
  fallback: { reason: REASON, retry: noop },
};
const PHONE = { width: 360, maxWidth: '100%' } as const;

function BarButton({ label, icon }: { label: string; icon: typeof Pause }) {
  return (
    <button type="button" className={tile.stageButton} aria-label={label} title={label}>
      <Icon icon={icon} />
    </button>
  );
}

/** The first controls of the row, the same in both cases. */
function Lead() {
  return (
    <>
      <button type="button" className={tile.stageStep} aria-label="Back 10 seconds">
        −10s
      </button>
      <BarButton label="Pause" icon={Pause} />
      <button type="button" className={tile.stageStep} aria-label="Forward 10 seconds" disabled>
        +10s
      </button>
      <button
        type="button"
        className={tile.stageButton}
        data-text=""
        aria-label="Playback speed, 1×"
        disabled
      >
        <span aria-hidden="true">1×</span>
      </button>
    </>
  );
}

function RightRow() {
  return (
    <figure className={tile.tile} style={PHONE} aria-label="Bakery, one camera on a phone">
      <StageRow
        name="Bakery"
        corner={<BarButton label="Full screen" icon={Maximize} />}
        over={
          <span className={tile.stageTray} data-over="">
            <span className={tile.qualityWhy} aria-hidden="true">
              {fallbackWhy(QUALITY)}
            </span>
          </span>
        }
      >
        <Lead />
        <BarButton label="PTZ" icon={Joystick} />
        <QualitySwitch quality={QUALITY} inTray={false} mark />
        <BarButton label="Debug" icon={Activity} />
        <BarButton label="Keyboard shortcuts" icon={Layers2} />
        <BarButton label="Camera settings" icon={Settings} />
      </StageRow>
    </figure>
  );
}

/**
 * A row that scrolls with Full screen in it (the first build of 2026-11-20): at 360 px the row's
 * edge cuts it in half, so it looks like a broken button.
 */
function WrongCutFullScreen() {
  return (
    <figure className={tile.tile} style={PHONE} aria-label="Bakery, Full screen in the row">
      <StageRow name="Bakery">
        <Lead />
        <BarButton label="Hold to talk" icon={Mic} />
        <BarButton label="Turn sound on" icon={VolumeX} />
        <BarButton label="Full screen" icon={Maximize} />
        <BarButton label="PTZ" icon={Joystick} />
        <QualitySwitch quality={QUALITY} inTray={false} mark />
      </StageRow>
    </figure>
  );
}

/** The bar before 2026-11-20: the rest behind "⋯", its tray open over the picture. */
function WrongTray() {
  return (
    <figure className={tile.tile} style={PHONE} aria-label="Bakery, the old tray">
      <div className={tile.stageBar} role="toolbar" aria-label="Controls of Bakery">
        <Lead />
        <BarButton label="Full screen" icon={Maximize} />
        <span className={tile.stageBarEnd} data-compact="">
          <button
            type="button"
            className={tile.stageButton}
            aria-label={`More controls, ${fallbackShort(REASON)}`}
            aria-expanded="true"
            data-marked=""
          >
            <Icon icon={Ellipsis} />
            <StatusDot tone="warning" className={tile.stageButtonMark} />
          </button>
          <span className={tile.stageTray} role="group" aria-label="More controls">
            <BarButton label="PTZ" icon={Joystick} />
            <BarButton label="Debug" icon={Activity} />
            <BarButton label="Keyboard shortcuts" icon={Layers2} />
            <QualitySwitch quality={QUALITY} inTray />
          </span>
        </span>
      </div>
    </figure>
  );
}

export function PhoneRowSpecimen() {
  const good = {
    example: <RightRow />,
    why: 'every control one swipe of the row away, the next one peeking out under a short fade; Full screen an icon at the picture’s bottom-right corner («In the video corner»); LQ/HQ carries the fallback dot itself and the reason stands over the picture.',
  };
  return (
    <>
      <DoDont
        good={good}
        bad={{
          example: <WrongTray />,
          why: 'a "⋯" tray on one camera’s phone bar hides the controls one tap away and covers the picture.',
        }}
      />
      <DoDont
        good={good}
        bad={{
          example: <WrongCutFullScreen />,
          why: 'a Full screen button cut in half at the row’s edge reads as broken, and it is the control people look for first.',
        }}
      />
    </>
  );
}
