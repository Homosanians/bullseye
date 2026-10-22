import { LogOut } from 'lucide-react';
import { Icon } from '../components/Icon';
import { ThemeToggle } from '../components/ThemeToggle';
import styles from './screens.module.css';

export interface MoreAccountProps {
  userName: string;
  onSignOut: () => void;
}

/**
 * The account part of the phone's More sheet: who is signed in, the light and dark switch (the
 * top bar's on a wider screen) and Sign out (the account menu's).
 */
export function MoreAccount({ userName, onSignOut }: MoreAccountProps) {
  return (
    <div className={styles.moreAccount}>
      <div className={styles.moreAccountRow}>
        <span className={styles.moreAccountName}>Signed in as {userName}</span>
        <ThemeToggle />
      </div>
      <button type="button" className={styles.moreSignOut} onClick={onSignOut}>
        <Icon icon={LogOut} />
        Sign out
      </button>
    </div>
  );
}
