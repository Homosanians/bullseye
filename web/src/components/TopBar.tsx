import { Globe } from 'lucide-react';
import { Avatar } from './Avatar';
import type { ReactNode, Ref } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './TopBar.module.css';

export interface TopBarProps {
  siteName: string;
  /** The signed-in user; shown as the round avatar with the name for assistive technology. */
  userName?: string;
  /** Extra content of the right group, before the avatar. */
  children?: ReactNode;
  /** Where the current screen puts its controls: after the site name, and after everything else (after the health dot). */
  startSlotRef?: Ref<HTMLDivElement>;
  endSlotRef?: Ref<HTMLDivElement>;
  /** On a phone the start slot takes the place of the title (the site name). */
  replaceTitle?: boolean;
  className?: string;
}

export function TopBar({
  siteName,
  userName,
  children,
  startSlotRef,
  endSlotRef,
  replaceTitle = false,
  className,
}: TopBarProps) {
  return (
    <header className={cx(styles.topbar, replaceTitle && styles.replaceTitle, className)}>
      <div className={styles.site}>
        <Icon icon={Globe} size="sm" className={styles.siteIcon} />
        <span className={styles.siteName}>{siteName}</span>
      </div>
      <div ref={startSlotRef} className={styles.startSlot} />
      <div className={styles.end}>
        {children}
        {userName && (
          <span className={styles.avatar}>
            <Avatar name={userName} size="sm" />
            <span className="sr-only">Signed in as {userName}</span>
          </span>
        )}
        <div ref={endSlotRef} className={styles.endSlot} />
      </div>
    </header>
  );
}
