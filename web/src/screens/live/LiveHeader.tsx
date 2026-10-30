import { Activity, Maximize, SlidersHorizontal } from 'lucide-react';
import { useCallback, useRef, type ReactNode, type RefObject } from 'react';
import { PHONE_QUERY } from '../../breakpoints';
import { Icon } from '../../components/Icon';
import { TopBarSlot } from '../../components/TopBarSlots';
import { useMediaQuery } from '../../components/useMediaQuery';
import styles from './LiveHeader.module.css';
import { LiveHeaderMenu, type LiveHeaderMenuItem } from './LiveHeaderMenu';

export interface LiveHeaderProps {
  /** Full screen for the grid; null where it is not offered (the one-camera view). */
  fullscreen: { supported: boolean; enter(): void } | null;
  /** The View options control (its own button and panel). */
  viewOptions: ReactNode;
  /** What goes before the page's title, in the start slot (Task 5b's view selector). */
  start?: ReactNode;
  /** The full-screen button, so that leaving full screen can put the focus back on it. */
  enterButton: RefObject<HTMLButtonElement | null>;
  /**
   * Opens the system cards in a sheet: on a phone whose grid shows its standing timeline the
   * "System status" button is not over the cameras, and the "⋯" menu has it first.
   */
  systemStatus?: () => void;
  /**
   * Shown at the top of the phone's "⋯" sheet, above its rows: the Alert type chips of the grid
   *.
   */
  menuTop?: ReactNode;
}

/**
 * What the Live screen puts in the app's top bar (Task 5a; design 2.1, PR 179 Q1): there is no
 * toolbar row above the tiles. On a tablet or a desktop the end slot holds View options, then Full
 * screen. On a phone they are in the "⋯" menu: the bar has no room for them beside the title.
 */
export function LiveHeader({
  fullscreen,
  viewOptions,
  start,
  enterButton,
  systemStatus,
  menuTop,
}: LiveHeaderProps) {
  const phone = useMediaQuery(PHONE_QUERY);
  /** On a phone, holds View options' own button out of sight: the menu's row presses it. */
  const hiddenOptions = useRef<HTMLSpanElement>(null);
  const canEnter = fullscreen !== null && fullscreen.supported;

  const openOptions = useCallback(() => {
    hiddenOptions.current?.querySelector('button')?.click();
  }, []);

  let end: ReactNode;
  if (phone) {
    const optionsItem: LiveHeaderMenuItem = {
      id: 'view-options',
      label: 'View options',
      icon: SlidersHorizontal,
      onSelect: openOptions,
    };
    const statusItems: LiveHeaderMenuItem[] =
      systemStatus === undefined
        ? []
        : [{ id: 'system-status', label: 'System status', icon: Activity, onSelect: systemStatus }];
    const items: LiveHeaderMenuItem[] = canEnter
      ? [
          ...statusItems,
          optionsItem,
          {
            id: 'fullscreen',
            label: 'Full screen',
            icon: Maximize,
            onSelect: () => {
              fullscreen.enter();
            },
          },
        ]
      : [...statusItems, optionsItem];
    end = (
      <>
        <LiveHeaderMenu items={items} top={menuTop} />
        {/* Its panel is a sheet in a portal: hiding the button hides nothing else. */}
        <span ref={hiddenOptions} hidden>
          {viewOptions}
        </span>
      </>
    );
  } else {
    end = (
      <>
        {viewOptions}
        {canEnter && (
          <button
            ref={enterButton}
            type="button"
            className={styles.wallButton}
            aria-label="Full screen"
            title="Full screen (F)"
            onClick={() => {
              fullscreen.enter();
            }}
          >
            <Icon icon={Maximize} size="sm" />
          </button>
        )}
      </>
    );
  }

  return (
    <>
      {start !== undefined && (
        <TopBarSlot at="start" replaceTitle>
          {start}
        </TopBarSlot>
      )}
      <TopBarSlot at="end">{end}</TopBarSlot>
    </>
  );
}
