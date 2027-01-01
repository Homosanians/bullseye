import { KeyRound, LogOut, SlidersHorizontal } from 'lucide-react';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Me } from '../api/types';
import styles from './screens.module.css';
import { Avatar } from '../components/Avatar';
import { cx } from '../components/cx';
import { Icon } from '../components/Icon';
import { Status } from '../components/Status';
import { navigate } from '../navigation';
import { areaHref } from './areas';
import { ChangePasswordDialog, type LatePasswordAnswer } from './ChangePassword';
import { LEVEL_LABEL } from './settings/PermissionTree';
import { useDismiss } from './useDismiss';

export interface UserMenuProps {
  userName: string;
  /** Who is signed in: their role is said under their name. */
  me?: Me | null;
  onSignOut: () => void;
  /** The answer to a password change that came after its dialog was closed; null once it is being changed again. */
  onLatePassword: (answer: LatePasswordAnswer | null) => void;
}

/** A person's role, as the account menu says it under their name: Administrator, or their level. */
export function useRoleWords(me: Me | null | undefined): string | null {
  const { t } = useTranslation('core');
  if (!me) return null;
  return me.isAdmin ? t('accountMenu.administrator') : LEVEL_LABEL[me.level];
}

/**
 * The round avatar of the top bar: a menu with who is signed in (name and role), then Preferences,
 * Change password and Sign out.
 */
export function UserMenu({ userName, me = null, onSignOut, onLatePassword }: UserMenuProps) {
  const { t } = useTranslation('core');
  const role = useRoleWords(me);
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
          <div className={styles.accountWho}>
            <Avatar name={userName} size="md" />
            <span className={styles.accountWhoText}>
              <span className={styles.accountName}>{userName}</span>
              {role !== null && <span className={styles.accountRole}>{role}</span>}
            </span>
          </div>
          <button
            ref={firstItem}
            type="button"
            role="menuitem"
            className={cx(styles.menuItem, styles.accountItem)}
            onClick={() => {
              setOpen(false);
              navigate(areaHref('preferences'));
            }}
          >
            <Icon icon={SlidersHorizontal} size="sm" />
            {t('accountMenu.preferences')}
          </button>
          <button
            type="button"
            role="menuitem"
            className={cx(styles.menuItem, styles.accountItem)}
            onClick={() => {
              setOpen(false);
              setChanged(false);
              onLatePassword(null);
              setChanging(true);
            }}
          >
            <Icon icon={KeyRound} size="sm" />
            {t('accountMenu.changePassword')}
          </button>
          <button
            type="button"
            role="menuitem"
            className={cx(styles.menuItem, styles.accountItem)}
            onClick={() => {
              setOpen(false);
              onSignOut();
            }}
          >
            <Icon icon={LogOut} size="sm" />
            {t('accountMenu.signOut')}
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
          onLateAnswer={onLatePassword}
        />
      )}
      <Status className="sr-only">{changed ? 'Password changed.' : null}</Status>
    </div>
  );
}
