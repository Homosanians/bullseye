import { X } from 'lucide-react';
import { useId, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { Icon } from './Icon';
import styles from './SidePanel.module.css';
import { TabPanel, Tabs, type TabItem } from './Tabs';
import { useFocusTrap } from './useFocusTrap';

export interface SidePanelProps<Tab extends string> {
  title: string;
  /** Called on Escape, the close button, and a press on the page beside the panel. */
  onClose: () => void;
  /** Icon tabs under the title (overview, settings, …). Without them the panel has one view. */
  tabs?: readonly TabItem<Tab>[];
  tab?: Tab;
  onTabChange?: (tab: Tab) => void;
  /** At the bottom, outside the scrolling content: Cancel and Save. */
  footer?: ReactNode;
  children: ReactNode;
}

/**
 * The panel that opens from the right over the page (400 px; the whole width on a phone): the
 * title centred, close at the right, optional icon tabs, scrolling content. It is a modal dialog:
 * the page behind is inert, the focus moves in and stays in, Escape closes it, and the focus
 * returns to where it was (the table row that opened it).
 */
export function SidePanel<Tab extends string>({
  title,
  onClose,
  tabs,
  tab,
  onTabChange,
  footer,
  children,
}: SidePanelProps<Tab>) {
  const titleId = useId();
  const idBase = useId().replaceAll(':', '');
  const layer = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  useFocusTrap(layer, panel, { onEscape: onClose });

  const content =
    tabs && tab !== undefined ? (
      <TabPanel idBase={idBase} value={tab} className={styles.content}>
        {children}
      </TabPanel>
    ) : (
      <div className={styles.content}>{children}</div>
    );

  return createPortal(
    // A press beside the panel closes it; Escape and the close button do the same for the keyboard.
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div
      ref={layer}
      className={styles.layer}
      data-testid="side-panel-layer"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) onClose();
      }}
    >
      <div
        ref={panel}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        className={styles.panel}
      >
        <div className={styles.head}>
          <h2 id={titleId} className={styles.title}>
            {title}
          </h2>
          <button
            type="button"
            className={styles.close}
            aria-label="Close"
            data-trap-skip=""
            onClick={onClose}
          >
            <Icon icon={X} />
          </button>
        </div>
        {tabs && tab !== undefined && onTabChange && (
          <div className={styles.tabs}>
            <Tabs
              label={`${title} views`}
              tabs={tabs}
              value={tab}
              onChange={onTabChange}
              idBase={idBase}
              variant="icons"
            />
          </div>
        )}
        {content}
        {footer && <div className={styles.footer}>{footer}</div>}
      </div>
    </div>,
    document.body,
  );
}

export interface KeyValueItem {
  key: string;
  label: string;
  value: ReactNode;
}

/** Label left in the muted grey, value right-aligned: the facts of a device or a volume. */
export function KeyValueList({
  items,
  className,
}: {
  items: readonly KeyValueItem[];
  className?: string;
}) {
  return (
    <dl className={className ? `${styles.kv} ${className}` : styles.kv}>
      {items.map((item) => (
        <div key={item.key} className={styles.kvRow}>
          <dt>{item.label}</dt>
          <dd>{item.value}</dd>
        </div>
      ))}
    </dl>
  );
}
