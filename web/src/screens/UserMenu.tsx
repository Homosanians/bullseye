import { useCallback, useEffect, useRef, useState } from 'react';
import styles from './screens.module.css';
import { useDismiss } from './useDismiss';

export interface UserMenuProps {
  userName: string;
  onSignOut: () => void;
}

/** The round avatar of the top bar: a menu button with one item, Sign out. */
export function UserMenu({ userName, onSignOut }: UserMenuProps) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const firstItem = useRef<HTMLButtonElement>(null);

  const close = useCallback((byKeyboard: boolean) => {
    setOpen(false);
    if (byKeyboard) trigger.current?.focus();
  }, []);
  useDismiss(open, root, close);

  useEffect(() => {
    if (open) firstItem.current?.focus();
  }, [open]);

  return (
    <div ref={root} className={styles.userMenu}>
      <button
        ref={trigger}
        type="button"
        className={styles.avatarButton}
        aria-label={`Signed in as ${userName}`}
        aria-haspopup="menu"
        aria-expanded={open}
        onClick={() => {
          setOpen((was) => !was);
        }}
      />
      {open && (
        <div role="menu" aria-label="Account" className={styles.popup}>
          <button
            ref={firstItem}
            type="button"
            role="menuitem"
            className={styles.menuItem}
            onClick={() => {
              setOpen(false);
              onSignOut();
            }}
          >
            Sign out
          </button>
        </div>
      )}
    </div>
  );
}
