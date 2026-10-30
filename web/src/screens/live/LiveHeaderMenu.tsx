import { Ellipsis, type LucideIcon } from 'lucide-react';
import { useId, useRef, useState, type ReactNode } from 'react';
import { flushSync } from 'react-dom';
import { BottomSheet } from '../../components/BottomSheet';
import { Icon } from '../../components/Icon';
import { focusIsFree } from '../focusFree';
import styles from './LiveHeaderMenu.module.css';

export interface LiveHeaderMenuItem {
  id: string;
  label: string;
  icon: LucideIcon;
  onSelect(): void;
  /** Set when the item cannot run now: the reason, said in words under its name. */
  disabled?: string;
}

export interface LiveHeaderMenuProps {
  items: readonly LiveHeaderMenuItem[];
  /** The button's name and the sheet's title. */
  label?: string;
  /** Shown in the sheet above the rows, such as filter chips. */
  top?: ReactNode;
}

/**
 * The phone's overflow menu of the Live header (design 2.1, Task L3): at phone width the top bar
 * cannot hold View options, Full screen and the view selector together, so one "⋯" holds the rare
 * ones. It opens a sheet from the bottom edge with one finger-high row per item. Escape, the close
 * button and a tap on the scrim close it, and the focus goes back to the button.
 *
 * An item runs once the sheet has gone, so that what it opens (another sheet, full screen) starts
 * from the page with the focus on the button, as if the button had opened it.
 */
export function LiveHeaderMenu({ items, label = 'More Live options', top }: LiveHeaderMenuProps) {
  const [open, setOpen] = useState(false);
  const reasons = useId();
  const button = useRef<HTMLButtonElement>(null);
  const close = () => {
    setOpen(false);
  };
  /**
   * A press on the scrim: the sheet hands the focus back as it goes, and the press's own default
   * then drops it on the page. It is put back on the button, unless the press gave it to something.
   */
  const closeFromOutside = () => {
    close();
    window.setTimeout(() => {
      if (focusIsFree()) button.current?.focus();
    }, 0);
  };

  return (
    <>
      <button
        ref={button}
        type="button"
        className={styles.button}
        aria-label={label}
        aria-haspopup="dialog"
        aria-expanded={open}
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        <Icon icon={Ellipsis} />
      </button>
      {open && (
        <BottomSheet title={label} onClose={closeFromOutside}>
          {top !== undefined && <div className={styles.top}>{top}</div>}
          <ul className={styles.list}>
            {items.map((item) => {
              const reasonId = `${reasons}-${item.id}`;
              return (
                <li key={item.id}>
                  <button
                    type="button"
                    className={styles.row}
                    // aria-disabled, not disabled: the row keeps its stop, so its reason is read.
                    aria-disabled={item.disabled !== undefined ? true : undefined}
                    aria-describedby={item.disabled !== undefined ? reasonId : undefined}
                    onClick={() => {
                      if (item.disabled !== undefined) return;
                      // The sheet goes first (and gives the focus back to the button), then the item runs,
                      // still inside the press: full screen needs the user's gesture.
                      flushSync(close);
                      item.onSelect();
                    }}
                  >
                    <Icon icon={item.icon} />
                    <span className={styles.rowText}>
                      <span>{item.label}</span>
                      {item.disabled !== undefined && (
                        <span id={reasonId} className={styles.reason}>
                          {item.disabled}
                        </span>
                      )}
                    </span>
                  </button>
                </li>
              );
            })}
          </ul>
        </BottomSheet>
      )}
    </>
  );
}
