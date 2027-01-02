import { ChevronRight, KeyRound, LogOut, SlidersHorizontal } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { Me } from '../api/types';
import { Avatar } from '../components/Avatar';
import { Icon } from '../components/Icon';
import { Status } from '../components/Status';
import { ThemeToggle } from '../components/ThemeToggle';
import { areaHref } from './areas';
import { ChangePasswordDialog } from './ChangePassword';
import { latePasswordWords } from './LatePasswordAnswer';
import type { OwnPassword } from './ownPassword';
import styles from './screens.module.css';
import { useRoleWords } from './UserMenu';

export interface MoreAccountProps {
  userName: string;
  /** Who is signed in: their role is said under their name. */
  me?: Me | null;
  onSignOut: () => void;
  /** The changes of their own password, with the answer that came after the dialog was closed. */
  ownPassword: OwnPassword;
}

/**
 * The account part of the phone's More sheet, which has no avatar: who is signed in (name and role)
 * with the theme menu beside them, then Preferences, Change password and Sign out.
 */
export function MoreAccount({ userName, me = null, onSignOut, ownPassword }: MoreAccountProps) {
  const { t } = useTranslation('core');
  const role = useRoleWords(me);
  const [changing, setChanging] = useState(false);
  const [changed, setChanged] = useState(false);
  // The sheet covers the page and its message, so the same is said here while it is open.
  const words = ownPassword.late === null ? null : latePasswordWords(t, ownPassword.late);
  return (
    <div className={styles.moreAccount}>
      <div className={styles.moreAccountRow}>
        <span className={styles.accountWho}>
          <Avatar name={userName} size="md" />
          <span className={styles.accountWhoText}>
            <span className={styles.accountName}>{userName}</span>
            {role !== null && <span className={styles.accountRole}>{role}</span>}
          </span>
        </span>
        <ThemeToggle />
      </div>
      <a href={areaHref('preferences')} className={styles.moreSignOut}>
        <Icon icon={SlidersHorizontal} />
        <span className={styles.morePreferences}>{t('accountMenu.preferences')}</span>
        <Icon icon={ChevronRight} />
      </a>
      <button
        type="button"
        className={styles.moreSignOut}
        onClick={() => {
          setChanged(false);
          ownPassword.forget();
          setChanging(true);
        }}
      >
        <Icon icon={KeyRound} />
        {t('accountMenu.changePassword')}
      </button>
      <button type="button" className={styles.moreSignOut} onClick={onSignOut}>
        <Icon icon={LogOut} />
        {t('accountMenu.signOut')}
      </button>
      {changing && (
        <ChangePasswordDialog
          onDone={() => {
            setChanging(false);
            setChanged(true);
          }}
          onClose={() => {
            setChanging(false);
          }}
          ownPassword={ownPassword}
        />
      )}
      <Status className="sr-only">{changed ? 'Password changed.' : null}</Status>
      <Status className={styles.morePasswordAnswer}>
        {words && [words.title, words.reason].filter(Boolean).join('. ')}
      </Status>
    </div>
  );
}
