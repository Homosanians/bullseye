import { useCallback, useEffect, useId, useRef, useState } from 'react';
import { SlidersHorizontal } from 'lucide-react';
import { BottomSheet } from '../../components/BottomSheet';
import { Icon } from '../../components/Icon';
import { Popover } from '../../components/Popover';
import { CompactRows } from '../../components/SettingRow';
import { useMediaQuery } from '../../components/useMediaQuery';
import { PHONE_QUERY } from '../../breakpoints';
import { useDismiss } from '../../screens/useDismiss';
import { TalkSettingsPanel } from './TalkSettingsPanel';
import styles from './TalkButton.module.css';

export const TALK_SETTINGS = 'Talk settings';

/**
 * The talk's settings beside "Hold to talk": a bar button that opens `TalkSettingsPanel` in a
 * popover over the stage, or a bottom sheet on a phone. Escape or a press outside closes it; the
 * focus moves into it when it opens and back to the button when it closes by the keyboard.
 */
export function TalkSettingsButton() {
  const panelId = useId();
  const phone = useMediaQuery(PHONE_QUERY);
  const root = useRef<HTMLSpanElement>(null);
  const body = useRef<HTMLDivElement>(null);
  const [trigger, setTrigger] = useState<HTMLButtonElement | null>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) trigger?.focus();
    },
    [trigger],
  );
  useDismiss(open && !phone, root, close);
  useEffect(() => {
    if (open && !phone) body.current?.focus();
  }, [open, phone]);

  return (
    <span ref={root} className={styles.talk}>
      <button
        ref={setTrigger}
        type="button"
        className={styles.settingsButton}
        aria-label={TALK_SETTINGS}
        title={TALK_SETTINGS}
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        aria-haspopup="dialog"
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        <Icon icon={SlidersHorizontal} />
      </button>
      {open && phone && (
        <BottomSheet
          title={TALK_SETTINGS}
          onClose={() => {
            close(true);
          }}
        >
          <CompactRows value>
            <TalkSettingsPanel />
          </CompactRows>
        </BottomSheet>
      )}
      {open && !phone && (
        <Popover
          anchor={trigger}
          id={panelId}
          role="dialog"
          aria-label={TALK_SETTINGS}
          className={styles.settingsPopover}
        >
          <div ref={body} tabIndex={-1} className={styles.settingsBody}>
            <h3 className={styles.settingsTitle}>{TALK_SETTINGS}</h3>
            <CompactRows value>
              <TalkSettingsPanel />
            </CompactRows>
          </div>
        </Popover>
      )}
    </span>
  );
}
