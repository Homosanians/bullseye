import { useCallback, useEffect, useRef, useState } from 'react';
import styles from './screens.module.css';
import { Avatar } from '../components/Avatar';
import { Status } from '../components/Status';
import { ChangePasswordDialog } from './ChangePassword';
import { useDismiss } from './useDismiss';

export interface UserMenuProps {
  userName: string;
  onSignOut: () => void;
}

/** The round avatar of the top bar: a menu button with two items, Change password and Sign out. */
export function UserMenu({ userName, onSignOut }: UserMenuProps) {
  const [open, setOpen] = useState(false);
  const [changing, setChanging] = useState(false);
  const [changed, setChanged] = useState(false);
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
      >
        <Avatar name={userName} size="sm" />
      </button>
      {open && (
        <div role="menu" aria-label="Account" className={styles.popup}>
          <button
            ref={firstItem}
            type="button"
            role="menuitem"
            className={styles.menuItem}
            onClick={() => {
              setOpen(false);
              setChanged(false);
              setChanging(true);
            }}
          >
            Change password
          </button>
          <button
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
      {changing && (
        <ChangePasswordDialog
          onDone={() => {
            setChanging(false);
            setChanged(true);
            trigger.current?.focus();
          }}
          onClose={() => {
            setChanging(false);
          }}
        />
      )}
      <Status className="sr-only">{changed ? 'Password changed.' : null}</Status>
    </div>
  );
}
