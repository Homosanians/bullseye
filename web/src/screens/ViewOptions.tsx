import { SlidersHorizontal } from 'lucide-react';
import {
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  useSyncExternalStore,
  type ReactNode,
  type Ref,
} from 'react';
import { createPortal } from 'react-dom';
import { PHONE_LANDSCAPE_QUERY, PHONE_QUERY, STACKED_QUERY } from '../breakpoints';
import { BottomSheet } from '../components/BottomSheet';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { Radio } from '../components/Radio';
import { SegmentedControl } from '../components/SegmentedControl';
import { Switch } from '../components/Switch';
import { useFocusTrap } from '../components/useFocusTrap';
import { useMediaQuery } from '../components/useMediaQuery';
import { areaHref } from './areas';
import { useKeepSubOpen } from './keepSubOpen';
import { FIT_CHOICES, KEEP_SUB_OPEN_INFO, LABEL_CHOICES } from './liveOptions';
import type { ChangeResult, GlobalLivePath, LiveSettings } from './liveQuality';
import { autoClassColumns, COLUMNS_CHOICES, type ColumnsChoice } from './live/layout';
import { useLivePrefs } from './live/livePrefs';
import styles from './ViewOptions.module.css';

const QUALITY_CHOICES = [
  { value: 'auto', label: 'Auto' },
  { value: 'high', label: 'High' },
  { value: 'low', label: 'Low' },
];

/** What the popover says when the session may not change the settings (the server's 403). */
export const READ_ONLY_NOTE = 'Ask an admin to change these.';
export const SAVE_FAILED_NOTE = 'The change could not be saved.';

const plural = (count: number) =>
  count === 1 ? '1 camera has its own' : `${count} cameras have their own`;

/** The note under a setting that cameras can override, with the way to the Settings. */
function OwnNote({ count }: { count: number }) {
  if (count === 0) return null;
  return (
    <p className={styles.optionsNote}>
      {plural(count)}. <a href={`${areaHref('settings')}/general`}>Settings</a>
    </p>
  );
}

function Row({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className={styles.optionsRow}>
      <span className={styles.optionsRowLabel}>{label}</span>
      {children}
    </div>
  );
}

/** A choice of this browser, not a setting of the box: it is never read-only. */
function KeepSubOpenRow() {
  const [keep, setKeep] = useKeepSubOpen();
  const noteId = useId();
  return (
    <div>
      <Switch
        label="Keep sub streams of all cameras open"
        checked={keep}
        describedBy={noteId}
        onChange={setKeep}
      />
      <p id={noteId} className={styles.optionsNote}>
        {KEEP_SUB_OPEN_INFO}
      </p>
    </div>
  );
}

const viewportWidth = () => window.innerWidth;
const onResize = (onChange: () => void) => {
  window.addEventListener('resize', onChange);
  return () => {
    window.removeEventListener('resize', onChange);
  };
};

/** The number Auto gives now: the grid's own, when the page passes it, else the width class's. */
function useAutoNumber(given: number | undefined): number {
  const width = useSyncExternalStore(onResize, viewportWidth);
  const landscapePhone = useMediaQuery(PHONE_LANDSCAPE_QUERY);
  return given ?? autoClassColumns(width, landscapePhone);
}

const toChoice = (value: string): ColumnsChoice =>
  COLUMNS_CHOICES.find((choice) => String(choice) === value) ?? 'auto';

/**
 * Columns (Task L7): Auto or 1 to 6, for All cameras and automatic views, kept by this browser.
 * A segmented control in the popover, a list of choices in the sheet. Never read-only.
 */
function ColumnsRow({ list, autoNumber }: { list: boolean; autoNumber: number }) {
  const [prefs, setPrefs] = useLivePrefs();
  const value = String(prefs.columns);
  const onChange = (next: string) => {
    setPrefs({ columns: toChoice(next) });
  };
  const autoLabel = `Auto (${String(autoNumber)})`;
  if (list) {
    return (
      <Row label="Columns">
        <RadioGroupList
          label="Columns"
          options={COLUMNS_CHOICES.map((choice) => ({
            value: String(choice),
            label:
              choice === 'auto'
                ? autoLabel
                : `${String(choice)} ${choice === 1 ? 'column' : 'columns'}`,
          }))}
          value={value}
          onChange={onChange}
        />
      </Row>
    );
  }
  return (
    <Row label="Columns">
      <SegmentedControl
        label="Columns"
        variant="track"
        className={styles.columns}
        options={COLUMNS_CHOICES.map((choice) => ({
          value: String(choice),
          label: choice === 'auto' ? autoLabel : String(choice),
        }))}
        value={value}
        onChange={onChange}
      />
    </Row>
  );
}

/** A choice of a few as a column of rows the height of a finger: the sheet's form of a segmented control. */
function RadioGroupList({
  label,
  options,
  value,
  onChange,
}: {
  label: string;
  options: readonly { value: string; label: string }[];
  value: string;
  onChange: (value: string) => void;
}) {
  const name = useId();
  return (
    <div role="radiogroup" aria-label={label} className={styles.choiceList}>
      {options.map((option) => (
        <Radio
          key={option.value}
          name={name}
          value={option.value}
          label={option.label}
          className={styles.choiceListItem}
          checked={option.value === value}
          onChange={() => {
            onChange(option.value);
          }}
        />
      ))}
    </div>
  );
}

/** A group of the options, under its heading. */
function Group({ title, children }: { title: string; children: ReactNode }) {
  const id = useId();
  return (
    <section role="group" aria-labelledby={id} className={styles.optionsGroup}>
      <h3 id={id} className={styles.optionsGroupTitle}>
        {title}
      </h3>
      {children}
    </section>
  );
}

interface BodyProps {
  settings: LiveSettings;
  readOnly: boolean;
  onChange: (path: GlobalLivePath, value: boolean | string) => void;
  failed: boolean;
  bodyRef: Ref<HTMLDivElement>;
  /** In the sheet: Columns is a list. */
  sheet: boolean;
  autoNumber: number;
  onMakeView?: () => void;
}

/**
 * Two groups (design 2.7): "This browser" holds this screen's own choices, which anyone may
 * change; "For everyone" holds the box's settings, the same as Settings › General › Live view,
 * read and written the same way, and read-only to a session that may not change them.
 */
function Body({
  settings,
  readOnly,
  onChange,
  failed,
  bodyRef,
  sheet,
  autoNumber,
  onMakeView,
}: BodyProps) {
  return (
    <div ref={bodyRef} className={styles.optionsBody}>
      <Group title="This browser">
        <ColumnsRow list={sheet} autoNumber={autoNumber} />
        <KeepSubOpenRow />
      </Group>
      <Group title="For everyone">
        <ForEveryone settings={settings} readOnly={readOnly} onChange={onChange} failed={failed} />
      </Group>
      {onMakeView && (
        <p className={styles.optionsNote}>
          Need an exact wall?{' '}
          <Button variant="link" className={styles.optionsLink} onClick={onMakeView}>
            Make a view
          </Button>
        </p>
      )}
    </div>
  );
}

/** The box's settings, as Settings › General › Live view has them. */
function ForEveryone({
  settings,
  readOnly,
  onChange,
  failed,
}: Pick<BodyProps, 'settings' | 'readOnly' | 'onChange' | 'failed'>) {
  return (
    <>
      <Row label="Labels">
        <SegmentedControl
          label="Labels"
          variant="track"
          fill
          options={LABEL_CHOICES.map((choice) => ({ ...choice, disabled: readOnly }))}
          value={settings.labels}
          onChange={(next) => {
            onChange('liveview.labels', next);
          }}
        />
      </Row>
      <Switch
        label="Dim the picture while catching up"
        checked={settings.dim}
        disabled={readOnly}
        onChange={(next) => {
          onChange('liveview.dim_when_catching_up', next);
        }}
      />
      <Switch
        label="Thumbnails follow the playback time"
        checked={settings.follow}
        disabled={readOnly}
        onChange={(next) => {
          onChange('liveview.thumbnails_follow_playback', next);
        }}
      />
      <Row label="Picture">
        <SegmentedControl
          label="Picture"
          variant="track"
          fill
          options={FIT_CHOICES.map((choice) => ({ ...choice, disabled: readOnly }))}
          value={settings.fit}
          onChange={(next) => {
            onChange('liveview.fit', next);
          }}
        />
        <OwnNote count={settings.overrides.fit} />
      </Row>
      <Switch
        label="Seamless tiles"
        checked={settings.seamless}
        disabled={readOnly}
        onChange={(next) => {
          onChange('liveview.seamless_tiles', next);
        }}
      />
      <Row label="Live quality">
        <SegmentedControl
          label="Live quality"
          variant="track"
          fill
          options={QUALITY_CHOICES.map((choice) => ({ ...choice, disabled: readOnly }))}
          value={settings.quality}
          onChange={(next) => {
            onChange('liveview.quality', next);
          }}
        />
        <OwnNote count={settings.overrides.quality} />
      </Row>
      {readOnly && (
        <p className={styles.optionsNote} role="status">
          {READ_ONLY_NOTE}
        </p>
      )}
      {failed && !readOnly && (
        <p className={styles.optionsNote} role="alert">
          {SAVE_FAILED_NOTE}
        </p>
      )}
    </>
  );
}

/** The popover on a wide screen: under its button, over a clear layer that takes a press outside. */
function Popover({
  anchor,
  measure,
  titleId,
  onClose,
  children,
}: {
  anchor: DOMRect | null;
  /** Where the button is now, for when the window is resized. */
  measure: () => DOMRect | null;
  titleId: string;
  onClose: () => void;
  children: ReactNode;
}) {
  const layer = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  useFocusTrap(layer, panel, { onEscape: onClose });
  const [rect, setRect] = useState(anchor);
  const [view, setView] = useState({ width: window.innerWidth, height: window.innerHeight });
  // A resize moves the button and the edges: the panel is placed again.
  useEffect(() => {
    const place = () => {
      setRect(measure());
      setView({ width: window.innerWidth, height: window.innerHeight });
    };
    window.addEventListener('resize', place);
    return () => {
      window.removeEventListener('resize', place);
    };
  }, [measure]);
  const width = Math.min(320, view.width - 16);
  const left = rect ? Math.max(8, Math.min(rect.left, view.width - width - 8)) : 8;
  // Under the button, but never lower than leaves room for a scrolling panel of 160 px.
  const top = Math.max(8, Math.min(rect ? rect.bottom + 4 : 48, view.height - 160));
  const maxHeight = view.height - top - 8;
  return createPortal(
    // A press outside the panel closes it; Escape does the same for the keyboard.
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div
      ref={layer}
      className={styles.optionsLayer}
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
        className={styles.optionsPopover}
        style={{ left, top, width, maxHeight, overflowY: 'auto' }}
      >
        <h2 id={titleId} className={styles.optionsTitle}>
          View options
        </h2>
        {children}
      </div>
    </div>,
    document.body,
  );
}

export interface ViewOptionsProps {
  settings: LiveSettings;
  className?: string;
  /**
   * The columns Auto gives the grid now (`autoColumns` with the choice 'auto'), shown as
   * "Auto (3)". Without it, the number of the viewport's width class.
   */
  autoColumns?: number;
  /** Opens New view: "Need an exact wall? Make a view". The link is hidden without it. */
  onMakeView?: () => void;
}

/**
 * The live page's View options (Task 63, grouped by Task L7): a sliders button that opens a
 * popover (a sheet on a phone and a tablet held upright) with how the grid looks.
 * - "This browser": Columns and keeping sub streams open, this screen's own choices, kept in the
 *   browser; anyone may change them.
 * - "For everyone": labels, dimming, the picture's fit, seamless tiles and the live quality. These
 *   are the global settings, the same as Settings › General › Live view; a change shows in the
 *   grid at once. A session that may not change global settings (the server refuses with 403)
 *   sees them read-only, with a note.
 */
export function ViewOptions({ settings, className, autoColumns, onMakeView }: ViewOptionsProps) {
  const [open, setOpen] = useState(false);
  /** Where the button was when it was pressed: the popover opens under it. */
  const [anchor, setAnchor] = useState<DOMRect | null>(null);
  const [readOnly, setReadOnly] = useState(false);
  const [failed, setFailed] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const titleId = useId();
  const panelId = useId();
  const phone = useMediaQuery(PHONE_QUERY);
  const stacked = useMediaQuery(STACKED_QUERY);
  const sheet = phone || stacked;

  const onChange = (path: GlobalLivePath, value: boolean | string) => {
    setFailed(false);
    void settings.change(path, value).then((result: ChangeResult) => {
      if (result === 'forbidden') setReadOnly(true);
      else if (result === 'failed') setFailed(true);
    });
  };
  const close = () => {
    setOpen(false);
  };
  const bodyRef = useRef<HTMLDivElement>(null);
  const autoNumber = useAutoNumber(autoColumns);
  const body = (
    <Body
      settings={settings}
      readOnly={readOnly}
      onChange={onChange}
      failed={failed}
      bodyRef={bodyRef}
      sheet={sheet}
      autoNumber={autoNumber}
      onMakeView={
        onMakeView &&
        (() => {
          close();
          onMakeView();
        })
      }
    />
  );
  // The control that was pressed is disabled now: the focus goes to the panel, never to the page.
  useEffect(() => {
    if (!readOnly) return;
    const panel = bodyRef.current?.closest<HTMLElement>('[role="dialog"]');
    if (panel && !panel.contains(document.activeElement)) panel.focus();
    else if (panel && document.activeElement?.matches(':disabled')) panel.focus();
  }, [readOnly]);
  const measure = useCallback(() => trigger.current?.getBoundingClientRect() ?? null, []);

  return (
    <>
      <button
        ref={trigger}
        type="button"
        className={className ? `${styles.optionsButton} ${className}` : styles.optionsButton}
        aria-label="View options"
        aria-haspopup="dialog"
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        onClick={() => {
          setAnchor(trigger.current?.getBoundingClientRect() ?? null);
          setOpen((was) => !was);
        }}
      >
        <Icon icon={SlidersHorizontal} size="sm" />
        <span className={styles.optionsButtonText}>View options</span>
      </button>
      {open && (
        <div id={panelId}>
          {sheet ? (
            <BottomSheet title="View options" onClose={close}>
              {body}
            </BottomSheet>
          ) : (
            <Popover anchor={anchor} measure={measure} titleId={titleId} onClose={close}>
              {body}
            </Popover>
          )}
        </div>
      )}
    </>
  );
}
