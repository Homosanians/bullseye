import { SlidersHorizontal } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState, type ReactNode, type Ref } from 'react';
import { createPortal } from 'react-dom';
import { PHONE_QUERY, STACKED_QUERY } from '../breakpoints';
import { BottomSheet } from '../components/BottomSheet';
import { Icon } from '../components/Icon';
import { SegmentedControl } from '../components/SegmentedControl';
import { Switch } from '../components/Switch';
import { useFocusTrap } from '../components/useFocusTrap';
import { useMediaQuery } from '../components/useMediaQuery';
import { areaHref } from './areas';
import { useKeepSubOpen } from './keepSubOpen';
import { FIT_CHOICES, KEEP_SUB_OPEN_INFO, LABEL_CHOICES } from './liveOptions';
import type { ChangeResult, GlobalLivePath, LiveSettings } from './liveQuality';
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

interface BodyProps {
  settings: LiveSettings;
  readOnly: boolean;
  onChange: (path: GlobalLivePath, value: boolean | string) => void;
  failed: boolean;
  bodyRef: Ref<HTMLDivElement>;
}

/** The controls: the same settings as Settings › General › Live view, read and written the same way. */
function Body({ settings, readOnly, onChange, failed, bodyRef }: BodyProps) {
  return (
    <div ref={bodyRef} className={styles.optionsBody}>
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
      <KeepSubOpenRow />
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
    </div>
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
}

/**
 * The live page's View options (Task 63): a sliders button that opens a popover (a sheet on a
 * phone and a tablet held upright) with how the grid looks: labels, dimming, the picture's fit,
 * seamless tiles and the live quality. These are the global settings, the same as Settings ›
 * General › Live view; a change shows in the grid at once. A session that may not change global
 * settings (the server refuses with 403) sees them read-only, with a note.
 */
export function ViewOptions({ settings, className }: ViewOptionsProps) {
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
  const body = (
    <Body
      settings={settings}
      readOnly={readOnly}
      onChange={onChange}
      failed={failed}
      bodyRef={bodyRef}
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
