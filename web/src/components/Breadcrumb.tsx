import { ChevronRight } from 'lucide-react';
import { Icon } from './Icon';
import styles from './Breadcrumb.module.css';

export interface BreadcrumbItem {
  label: string;
  /** Parents link somewhere; the last item is the current page and needs no link. */
  href?: string;
}

export interface BreadcrumbProps {
  items: readonly BreadcrumbItem[];
  className?: string;
}

export function Breadcrumb({ items, className }: BreadcrumbProps) {
  return (
    <nav aria-label="Breadcrumb" className={className}>
      <ol className={styles.breadcrumb}>
        {items.map((item, index) => {
          const current = index === items.length - 1;
          return (
            <li key={`${index}-${item.label}`} className={styles.item}>
              {index > 0 && <Icon icon={ChevronRight} size="xs" className={styles.separator} />}
              {item.href && !current ? (
                <a href={item.href}>{item.label}</a>
              ) : (
                <span aria-current={current ? 'page' : undefined}>{item.label}</span>
              )}
            </li>
          );
        })}
      </ol>
    </nav>
  );
}
