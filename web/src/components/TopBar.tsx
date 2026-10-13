import { Globe } from 'lucide-react';
import type { ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './TopBar.module.css';

export interface TopBarProps {
  siteName: string;
  /** The signed-in user; shown as the round avatar with the name for assistive technology. */
  userName?: string;
  /** Extra content of the right group, before the avatar. */
  children?: ReactNode;
  className?: string;
}

export function TopBar({ siteName, userName, children, className }: TopBarProps) {
  return (
    <header className={cx(styles.topbar, className)}>
      <div className={styles.site}>
        <Icon icon={Globe} size="sm" className={styles.siteIcon} />
        <span className={styles.siteName}>{siteName}</span>
      </div>
      <div className={styles.end}>
        {children}
        {userName && (
          <span className={styles.avatar}>
            <span className="sr-only">Signed in as {userName}</span>
          </span>
        )}
      </div>
    </header>
  );
}
