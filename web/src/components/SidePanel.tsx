import { X } from 'lucide-react';
import { useId, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react';
import { createPortal } from 'react-dom';
import { ConfirmDialog } from './ConfirmDialog';
import { cx } from './cx';
import { Icon } from './Icon';
import { useOpeningPress } from './openingPress';
import { CompactRows } from './SettingRow';
import styles from './SidePanel.module.css';
import { TabPanel, Tabs, type TabItem } from './Tabs';
import { useFocusTrap } from './useFocusTrap';

export interface SidePanelProps<Tab extends string> {
  title: string;
  /**
   * Called when the panel closes: the close button, Escape inside the panel, and (modal only) a
   * press beside it. With `dirty`, only after the person agreed to discard.
   */
  onClose: () => void;
  /**
   * `docked` (default): beside the page, which stays usable (choosing another row swaps the
   * panel's content); a named complementary region. `modal`: over the page, which is inert
   * behind a scrim (phones, create forms). `sheet`: docked, but rising from the bottom edge at the
   * whole width, BottomSheet's look, with the page above it usable (a phone's camera view, whose
   * picture stays in reach over it).
   */
  mode?: 'docked' | 'modal' | 'sheet';
  /** The panel holds unsaved edits: closing it asks first. */
  dirty?: boolean;
  /** Icon tabs under the title (overview, settings, …). Without them the panel has one view. */
  tabs?: readonly TabItem<Tab>[];
  tab?: Tab;
  onTabChange?: (tab: Tab) => void;
  /** At the bottom, outside the scrolling content: the save bar, or Cancel and Save. */
  footer?: ReactNode;
  /** Marks the content as one settings layer (`data-scope`), for its save bar. */
  scope?: string;
  /**
   * `default`: `--size-side-panel` (400 px). `camera`: `--size-camera-panel` (560 px), a camera's
   * panel, so each setting's label has room beside the one control column.
   */
  size?: 'default' | 'camera';
  children: ReactNode;
}

interface FrameProps {
  title: string;
  titleId: string;
  idBase: string;
  onCloseRequest: () => void;
  tabs?: readonly TabItem<string>[];
  tab?: string;
  onTabChange?: (tab: string) => void;
  footer?: ReactNode;
  children: ReactNode;
  titleRef: RefObject<HTMLHeadingElement | null>;
}

function Frame({
  title,
  titleId,
  idBase,
  onCloseRequest,
  tabs,
  tab,
  onTabChange,
  footer,
  children,
  titleRef,
}: FrameProps) {
  return (
    <>
      <div className={styles.head}>
        <h2 id={titleId} ref={titleRef} tabIndex={-1} className={styles.title}>
          {title}
        </h2>
        <button
          type="button"
          className={styles.close}
          aria-label="Close"
          data-trap-skip=""
          onClick={onCloseRequest}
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
      {/* A panel is too narrow for the page's label column: every row in it is compact, the label
          left and the control at its right end, never pushed past the panel's edge. */}
      <CompactRows value>
        {tabs && tab !== undefined ? (
          <TabPanel idBase={idBase} value={tab} className={styles.content}>
            {children}
          </TabPanel>
        ) : (
          <div className={styles.content}>{children}</div>
        )}
      </CompactRows>
      {footer && <div className={styles.footer}>{footer}</div>}
    </>
  );
}

/** The modal panel: a portal over a scrim, with the page inert and the focus trapped. */
function ModalPanel(props: FrameProps & { scope?: string; size?: 'default' | 'camera' }) {
  const isOpeningPress = useOpeningPress();
  const layer = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  useFocusTrap(layer, panel, { onEscape: props.onCloseRequest, initialFocus: 'container' });
  // A layout effect: the title has the focus in the commit that shows the panel, before the first paint.
  useLayoutEffect(() => {
    props.titleRef.current?.focus();
    // On open only.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  return createPortal(
    // A press beside the panel closes it; Escape and the close button do the same for the keyboard.
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div
      ref={layer}
      className={cx(styles.layer, styles.scrim)}
      data-testid="side-panel-layer"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget && !isOpeningPress(event)) props.onCloseRequest();
      }}
    >
      <div
        ref={panel}
        role="dialog"
        aria-modal="true"
        aria-labelledby={props.titleId}
        tabIndex={-1}
        className={cx(styles.panel, props.size === 'camera' && styles.camera)}
        data-scope={props.scope}
      >
        <Frame {...props} />
      </div>
    </div>,
    document.body,
  );
}

/** The docked panel: beside the page, which stays usable. */
function DockedPanel(
  props: FrameProps & { scope?: string; sheet?: boolean; size?: 'default' | 'camera' },
) {
  const panel = useRef<HTMLElement>(null);
  // A layout effect: the title has the focus in the commit that shows the panel, before the first paint.
  useLayoutEffect(() => {
    props.titleRef.current?.focus();
    // On open only.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  return (
    // Escape closes the panel from anywhere inside it; the close button does the same.
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions
    <aside
      ref={panel}
      aria-labelledby={props.titleId}
      className={cx(
        styles.panel,
        props.size === 'camera' && styles.camera,
        styles.docked,
        props.sheet && styles.panelSheet,
      )}
      data-scope={props.scope}
      onKeyDown={(event) => {
        // Only an Escape inside the panel's own page part: a dialog or tip it opened is portalled
        // elsewhere, and its Escape (which React bubbles through the portal) is its own.
        if (
          event.key === 'Escape' &&
          !event.defaultPrevented &&
          panel.current?.contains(event.target as Node)
        ) {
          event.preventDefault();
          props.onCloseRequest();
        }
      }}
    >
      <Frame {...props} />
    </aside>
  );
}

/**
 * The panel at the right (400 px; the whole width on a phone): the title centred, close at the
 * right, optional icon tabs, scrolling content and a footer. On open the focus goes to the title.
 * Docked by default; `modal` for phones and create forms. With `dirty`, closing asks
 * "Discard changes to …?" first (Cancel has the focus).
 */
export function SidePanel<Tab extends string>({
  title,
  onClose,
  mode = 'docked',
  dirty = false,
  tabs,
  tab,
  onTabChange,
  footer,
  scope,
  size = 'default',
  children,
}: SidePanelProps<Tab>) {
  const titleId = useId();
  const idBase = useId().replaceAll(':', '');
  const titleRef = useRef<HTMLHeadingElement>(null);
  const [asking, setAsking] = useState(false);

  const onCloseRequest = () => {
    if (dirty) setAsking(true);
    else onClose();
  };

  const frame: FrameProps & { scope?: string; size?: 'default' | 'camera' } = {
    title,
    titleId,
    idBase,
    onCloseRequest,
    tabs,
    tab,
    onTabChange: onTabChange as ((tab: string) => void) | undefined,
    footer,
    children,
    titleRef,
    scope,
    size,
  };

  return (
    <>
      {mode === 'modal' ? (
        <ModalPanel {...frame} />
      ) : (
        <DockedPanel {...frame} sheet={mode === 'sheet'} />
      )}
      {asking && (
        <ConfirmDialog
          title={`Discard changes to ${title}?`}
          confirmLabel="Discard changes"
          destructive
          onCancel={() => {
            setAsking(false);
          }}
          onConfirm={() => {
            setAsking(false);
            onClose();
          }}
        >
          The unsaved changes in this panel are lost.
        </ConfirmDialog>
      )}
    </>
  );
}

export interface KeyValueItem {
  key: string;
  label: string;
  value: ReactNode;
  /**
   * Why the value is what it is, on a muted second line under the row ("This camera was sending
   * video and stopped."): never joined to a state word with a colon.
   */
  detail?: ReactNode;
}

/**
 * Label left in the muted grey, value right-aligned: the facts of a device or a volume. A row's
 * `detail` is a muted second line across the whole row, under its label and value.
 */
export function KeyValueList({
  items,
  className,
}: {
  items: readonly KeyValueItem[];
  className?: string;
}) {
  return (
    <dl className={className ? `${styles.kv} ${className}` : styles.kv}>
      {items.map((item) => {
        const detail = item.detail != null && item.detail !== '';
        return (
          <div
            key={item.key}
            className={detail ? `${styles.kvRow} ${styles.kvRowWithDetail}` : styles.kvRow}
          >
            <dt>{item.label}</dt>
            <dd>{item.value}</dd>
            {detail && <dd className={styles.kvDetail}>{item.detail}</dd>}
          </div>
        );
      })}
    </dl>
  );
}
