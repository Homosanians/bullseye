import { useBusyAfterDelay } from '../components/busyDelay';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import styles from './ScreenPending.module.css';

/**
 * A screen or panel whose code is still on its way (it loads when first opened, `screens/areas.ts`):
 * nothing until --motion-busy-delay, so a quick load never flickers, then its place as skeleton
 * lines named for a screen reader by `label`, never words (README rule 24).
 */
export function ScreenPending({ label }: { label: string }) {
  const { busy, timer } = useBusyAfterDelay(true);
  if (!busy) return <div {...timer} />;
  return (
    <SkeletonGroup label={label} className={styles.pending}>
      <Skeleton width="40%" />
      <Skeleton />
      <Skeleton />
      <Skeleton width="70%" />
    </SkeletonGroup>
  );
}
