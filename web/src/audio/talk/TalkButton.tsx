import {
  use,
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  type CSSProperties,
  type KeyboardEvent,
  type PointerEvent,
} from 'react';
import { Mic } from 'lucide-react';
import { useApi } from '../../api/context';
import { Icon } from '../../components/Icon';
import { MicError } from './micCapture';
import {
  startTalk,
  TALK_CLOSE_BUSY,
  TALK_CLOSE_SPEAKER_LOST,
  TALK_CLOSE_UNSUPPORTED,
  TalkContext,
  type TalkEnd,
  type TalkSession,
} from './talkSession';
import styles from './TalkButton.module.css';

export const MIC_REFUSED = 'The browser did not allow the microphone.';
export const MIC_INSECURE = "Talking needs Bullseye's secure address.";
export const TALK_BUSY = 'Someone else is talking on this camera.';
export const TALK_UNSUPPORTED = 'This camera cannot play your voice.';
export const TALK_SPEAKER_LOST = 'The camera stopped taking your voice.';
/** The held button's description. */
export const TALKING = 'Talking';

/**
 * The words for a talk that ended by itself; null for an end that has none (a bad frame, 1007,
 * is this page's own fault; a dropped connection says nothing new).
 */
export function talkEndMessage(end: TalkEnd): string | null {
  if (end.kind === 'mic') {
    return end.error instanceof MicError && end.error.failure === 'insecure'
      ? MIC_INSECURE
      : MIC_REFUSED;
  }
  switch (end.code) {
    case TALK_CLOSE_BUSY:
      return TALK_BUSY;
    case TALK_CLOSE_UNSUPPORTED:
      return TALK_UNSUPPORTED;
    case TALK_CLOSE_SPEAKER_LOST:
      return TALK_SPEAKER_LOST;
    default:
      return null;
  }
}

interface TalkButtonProps {
  deviceId: string;
  /** Says the reason a talk ended in the view's polite region. */
  announce?: (text: string) => void;
  /** True from the press to the end of the talk: the tile ducks the camera's own sound meanwhile. */
  onTalking?: (talking: boolean) => void;
}

/**
 * "Hold to talk" (Task 19, D15): held by the pointer, a finger or the space key, it sends the
 * microphone to the camera's speaker. Letting go, the focus leaving it, the page going out of
 * sight or the window losing focus ends the talk and stops every microphone track. Why a talk
 * ended by itself is the button's tooltip and description, as the speaker's reasons are, and is
 * said aloud.
 */
export function TalkButton({ deviceId, announce, onTalking }: TalkButtonProps) {
  const api = useApi();
  const deps = use(TalkContext);
  const reasonId = useId();
  const [held, setHeld] = useState(false);
  const [level, setLevel] = useState(0);
  const [message, setMessage] = useState<string | null>(null);
  const session = useRef<TalkSession | null>(null);
  const latest = useRef({ announce, onTalking });
  useEffect(() => {
    latest.current = { announce, onTalking };
  });

  const end = useCallback(() => {
    const running = session.current;
    if (!running) return;
    session.current = null;
    running.stop();
    setHeld(false);
    setLevel(0);
    latest.current.onTalking?.(false);
  }, []);

  const begin = () => {
    if (session.current) return;
    setMessage(null);
    setHeld(true);
    latest.current.onTalking?.(true);
    const running = startTalk(api.talkUrl(deviceId), deps, {
      onLevel: setLevel,
      onEnd: (ended) => {
        if (session.current !== running) return;
        end();
        const words = talkEndMessage(ended);
        if (words === null) return;
        setMessage(words);
        latest.current.announce?.(words);
      },
    });
    session.current = running;
  };

  // The page out of sight or the window without focus ends the talk; so does leaving the view,
  // and another camera shown in the same tile.
  useEffect(() => {
    if (!held) return;
    const onHidden = () => {
      if (document.visibilityState === 'hidden') end();
    };
    window.addEventListener('blur', end);
    document.addEventListener('visibilitychange', onHidden);
    return () => {
      window.removeEventListener('blur', end);
      document.removeEventListener('visibilitychange', onHidden);
    };
  }, [held, end]);
  useEffect(() => end, [end, deviceId]);

  const onPointerDown = (event: PointerEvent<HTMLButtonElement>) => {
    if (event.pointerType === 'mouse' && event.button !== 0) return;
    // Held to this button: a drag off it still ends on the release, never sticks it on.
    try {
      event.currentTarget.setPointerCapture(event.pointerId);
    } catch {
      // A pointer the browser no longer has: the release ends it as well.
    }
    begin();
  };
  const onKeyDown = (event: KeyboardEvent<HTMLButtonElement>) => {
    if (event.key !== ' ') return;
    event.preventDefault();
    if (!event.repeat) begin();
  };
  const onKeyUp = (event: KeyboardEvent<HTMLButtonElement>) => {
    if (event.key !== ' ') return;
    event.preventDefault();
    end();
  };

  // Not a toggle (no aria-pressed): its name stays "Hold to talk", and while held its description
  // says "Talking"; otherwise why the last talk ended, if it ended by itself.
  const described = held ? TALKING : message;

  return (
    <span className={styles.talk} data-slot="talk">
      <button
        type="button"
        className={styles.button}
        aria-label="Hold to talk"
        data-held={held ? '' : undefined}
        title={message ?? 'Hold to talk'}
        aria-describedby={described === null ? undefined : reasonId}
        onPointerDown={onPointerDown}
        onPointerUp={end}
        onPointerCancel={end}
        onLostPointerCapture={end}
        onKeyDown={onKeyDown}
        onKeyUp={onKeyUp}
        onBlur={end}
        onContextMenu={(event) => {
          event.preventDefault();
        }}
      >
        <Icon icon={Mic} />
        {held && (
          <span
            className={styles.meter}
            data-meter=""
            aria-hidden="true"
            style={{ '--level': Math.min(1, level * 5) } as CSSProperties}
          />
        )}
        {described !== null && (
          <span id={reasonId} className="sr-only">
            {described}
          </span>
        )}
      </button>
    </span>
  );
}
