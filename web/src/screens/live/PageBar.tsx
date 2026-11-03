import { ChevronLeft, ChevronRight } from 'lucide-react';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import styles from './PageBar.module.css';

/**
 * The grid's pages (later D14's page bar): the previous
 * arrow, "Page 2 of 3" and the next arrow, centred under the tiles. Page Up and Page Down, the
 * wheel and a swipe turn the pages too (Live). Cycling (block 1j) adds its pause and play here.
 */
export function PageBar({
  page,
  pages,
  onPrevious,
  onNext,
}: {
  /** The page shown, from 0. */
  page: number;
  pages: number;
  onPrevious: () => void;
  onNext: () => void;
}) {
  return (
    <nav className={styles.livePageBar} aria-label="Camera pages" data-page-bar="">
      <Button
        icon
        variant="text"
        aria-label="Previous page"
        title="Previous page (Page Up)"
        disabled={page <= 0}
        onClick={onPrevious}
      >
        <Icon icon={ChevronLeft} />
      </Button>
      <span className={styles.livePageBarText} aria-live="polite">
        Page {page + 1} of {pages}
      </span>
      <Button
        icon
        variant="text"
        aria-label="Next page"
        title="Next page (Page Down)"
        disabled={page >= pages - 1}
        onClick={onNext}
      >
        <Icon icon={ChevronRight} />
      </Button>
    </nav>
  );
}
