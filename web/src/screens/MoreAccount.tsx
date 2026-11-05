import { KeyRound, LogOut } from 'lucide-react';
import { useState } from 'react';
import { Icon } from '../components/Icon';
import { Status } from '../components/Status';
import { ThemeToggle } from '../components/ThemeToggle';
import { ArmSwitch } from './alerts/ArmSwitch';
import { ChangePasswordDialog } from './ChangePassword';
import styles from './screens.module.css';

export interface MoreAccountProps {
  userName: string;
  onSignOut: () => void;
}

/**
 * The account part of the phone's More sheet: who is signed in, the light and dark switch and
 * Armed (the top bar's on a wider screen), Change password and Sign out (the account menu's).
 */
export function MoreAccount({ userName, onSignOut }: MoreAccountProps) {
  const [changing, setChanging] = useState(false);
  const [changed, setChanged] = useState(false);
  return (
    <div className={styles.moreAccount}>
      <div className={styles.moreAccountRow}>
        <span className={styles.moreAccountName}>Signed in as {userName}</span>
        <ThemeToggle />
      </div>
      <div className={styles.moreAccountRow}>
        <ArmSwitch className={styles.moreArm} wide />
      </div>
      <button
        type="button"
        className={styles.moreSignOut}
        onClick={() => {
          setChanged(false);
          setChanging(true);
        }}
      >
        <Icon icon={KeyRound} />
        Change password
      </button>
      <button type="button" className={styles.moreSignOut} onClick={onSignOut}>
        <Icon icon={LogOut} />
        Sign out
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
        />
      )}
      <Status className="sr-only">{changed ? 'Password changed.' : null}</Status>
    </div>
  );
}
