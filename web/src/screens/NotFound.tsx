import { areaHref } from './areas';
import styles from './screens.module.css';

/** What `#/<area>` shows for an area the signed-in user may not open: the same as a page that is not there. */
export function NotFound() {
  return (
    <div className={styles.notFound}>
      <h2>Page not found</h2>
      <p>There is nothing at this address.</p>
      <a href={areaHref('live')}>Go to Live</a>
    </div>
  );
}
