import { Link2, UserPlus } from 'lucide-react';
import { Card } from '../components/Card';
import styles from './screens.module.css';

export type PublicKind = 'share' | 'invite';

const WORDS: Readonly<Record<PublicKind, { title: string; icon: typeof Link2 }>> = {
  share: { title: 'Shared case', icon: Link2 },
  invite: { title: 'Invitation', icon: UserPlus },
};

/**
 * Stands in for the pages that need no sign-in: `#/share/<token>` (Task 26 replaces it with the
 * shared case) and `#/invite/<token>` (Task 23 replaces it with the invitation).
 *
 * It is drawn outside the signed-in shell and makes no call. The token is in the address after
 * the `#`, which the browser never sends; the page that replaces this one reads it from there and
 * sends it in a header, never in a path or a query.
 */
export function PublicPlaceholder({ kind }: { kind: PublicKind }) {
  const { title, icon } = WORDS[kind];
  return (
    <div className={styles.publicPage}>
      <main className={styles.publicCard}>
        <h1 className="sr-only">{title}</h1>
        <Card title={title} icon={icon}>
          <p>This page is not built yet.</p>
        </Card>
      </main>
    </div>
  );
}
