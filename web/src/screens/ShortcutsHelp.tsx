import { Layers2 } from 'lucide-react';
import { useCallback, useId, useRef, useState } from 'react';
import { Icon } from '../components/Icon';
import { Popover } from '../components/Popover';
import type { StageMode } from './stageKeys';
import styles from './screens.module.css';
import { useDismiss } from './useDismiss';

interface Shortcut {
  keys: readonly string[];
  does: string;
}

/** The keys of the one-camera view, as the map in stageKeys.ts has them. */
export function shortcutsOf(mode: StageMode): readonly Shortcut[] {
  if (mode === 'live') {
    return [
      { keys: ['Space'], does: 'Pause or resume' },
      { keys: ['L'], does: 'Resume live after a pause' },
      { keys: ['←'], does: 'Step back into Playback by the button’s step' },
      { keys: ['Shift', '←'], does: 'Step back 1 min' },
      { keys: ['Shift', 'D'], does: 'Debug' },
      { keys: ['Esc'], does: 'Back to all cameras' },
    ];
  }
  return [
    { keys: ['Space'], does: 'Play or pause' },
    { keys: ['←', '→'], does: 'Step back or forward by the button’s step' },
    { keys: ['Shift', '← →'], does: 'Step back or forward 1 min' },
    { keys: [',', '.'], does: 'One frame back or forward' },
    { keys: ['[', ']'], does: 'Slower or faster' },
    { keys: ['N', 'P'], does: 'Next or previous recording' },
    { keys: ['L'], does: 'Back to live' },
    { keys: ['I', 'O'], does: 'Start or end a clip at the playhead' },
    { keys: ['← →'], does: 'Move the focused clip handle 1 s (Shift: 10 s)' },
    { keys: ['Enter'], does: 'Add the clip to a case' },
    { keys: ['Shift', 'D'], does: 'Debug' },
    { keys: ['Esc'], does: 'Cancel the clip, or back to all cameras' },
  ];
}

/**
 * The "?" of the control bar: a small panel above it that lists the keys of the view in the
 * mode it is in. Escape, a press outside or moving on closes it. The panel is a `Popover`, so it
 * stays on the screen wherever the button is (in the tray of "⋯" on a phone too).
 */
export function ShortcutsHelp({ mode }: { mode: StageMode }) {
  const panelId = useId();
  const root = useRef<HTMLSpanElement>(null);
  const [trigger, setTrigger] = useState<HTMLButtonElement | null>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) trigger?.focus();
    },
    [trigger],
  );
  useDismiss(open, root, close);

  return (
    <span ref={root} className={styles.zoomControl}>
      <button
        ref={setTrigger}
        type="button"
        className={styles.stageButton}
        aria-label="Keyboard shortcuts"
        title="Keyboard shortcuts"
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        {/* Two overlapping rounded sheets, as the owner asked (2026-10-30, like the Shortcuts app's mark), not a "?". */}
        <Icon icon={Layers2} />
      </button>
      {open && (
        <Popover
          anchor={trigger}
          id={panelId}
          role="dialog"
          aria-label="Keyboard shortcuts"
          className={styles.shortcutsPanel}
        >
          <h3 className={styles.shortcutsTitle}>Keyboard shortcuts</h3>
          <dl className={styles.shortcutsList}>
            {shortcutsOf(mode).map((shortcut) => (
              <div key={shortcut.does} className={styles.shortcutsRow}>
                <dt>
                  {shortcut.keys.map((key) => (
                    <kbd key={key} className={styles.shortcutsKey}>
                      {key}
                    </kbd>
                  ))}
                </dt>
                <dd>{shortcut.does}</dd>
              </div>
            ))}
          </dl>
        </Popover>
      )}
    </span>
  );
}
