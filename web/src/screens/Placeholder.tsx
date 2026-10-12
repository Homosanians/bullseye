import { Card } from '../components/Card';
import type { ScreenProps } from './areas';
import styles from './screens.module.css';

/** Stands in for an area that has no screen yet. */
export function Placeholder({ area }: ScreenProps) {
  return (
    <div className={styles.page}>
      <Card title={area.label} icon={area.icon} className={styles.placeholderCard}>
        <p>This area is not built yet.</p>
      </Card>
    </div>
  );
}
