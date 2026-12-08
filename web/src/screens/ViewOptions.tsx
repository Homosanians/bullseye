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
import {
  PHONE_LANDSCAPE_QUERY,
  PHONE_QUERY,
  PHONE_UPRIGHT_QUERY,
  STACKED_QUERY,
  THUMBS_BOTTOM_QUERY,
} from '../breakpoints';
import { BottomSheet } from '../components/BottomSheet';
import { Button } from '../components/Button';
import { CameraFilterGroup, type CameraFilterCamera } from '../components/FilterColumn';
import { Icon } from '../components/Icon';
import { InfoTip } from '../components/InfoTip';
import { Radio } from '../components/Radio';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import {
  Setting,
  SettingsGroup,
  SettingsPanel,
  SettingsStack,
  SettingSummaryRow,
} from '../components/SettingsStack';
import { useSaveFailures, type SaveFailure } from '../components/saveFailure';
import { Switch } from '../components/Switch';
import { useFocusTrap } from '../components/useFocusTrap';
import { useMediaQuery } from '../components/useMediaQuery';
import { areaHref } from './areas';
import { useKeepSubOpen } from './keepSubOpen';
import {
  DIM_INFO,
  FIT_CHOICES,
  FIT_INFO,
  FOLLOW_INFO,
  KEEP_SUB_OPEN_INFO,
  EVENTS_OPEN_INFO,
  LABEL_CHOICES,
} from './liveOptions';
import type { ChangeResult, GlobalLivePath, LiveSettings } from './liveQuality';
import {
  autoColumns as columnsShown,
  COLUMNS_CHOICES,
  parseColumnsChoice,
  type ColumnsChoice,
} from './live/layout';
import { pickerOptions } from '../feed/FeedPicker';
import { useFilters } from '../filters/useFilters';
import { camerasSummary } from './live/camerasSummary';
import { parseTimelineEvents, useLivePrefs } from './live/livePrefs';
import styles from './ViewOptions.module.css';

const QUALITY_CHOICES = [
  { value: 'auto', label: 'Auto' },
  { value: 'high', label: 'High' },
  { value: 'low', label: 'Low' },
];

/** What the popover says when the session may not change the settings (the server's 403). */
export const READ_ONLY_NOTE = 'Ask an admin to change these.';

/** The rows' names, for what a failed save says aloud. */
const LIVE_LABELS: Record<GlobalLivePath, string> = {
  'liveview.quality': 'Live quality',
  'liveview.labels': 'Labels',
  'liveview.fit': 'Picture',
  'liveview.seamless_tiles': 'Seamless tiles',
  'liveview.dim_when_catching_up': 'Dim the picture while catching up',
  'liveview.thumbnails_follow_playback': 'Thumbnails follow the playback time',
};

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

/** The (i) after a label, as the settings rows have it. */
function Info({ about, text }: { about: string; text: string }) {
  return (
    <InfoTip about={about} placement="bottom">
      {text}
    </InfoTip>
  );
}

/** One setting: its label, its control and the control's note, close together. */
function Row({ label, info, children }: { label: string; info?: string; children: ReactNode }) {
  return (
    <Setting label={label} info={info !== undefined && <Info about={label} text={info} />}>
      {children}
    </Setting>
  );
}

/** A switch on a line of its own, its words on the left: a setting as any other. */
function SwitchLine(props: Parameters<typeof Switch>[0]) {
  return (
    <Setting>
      <Switch labelPlacement="start" {...props} />
    </Setting>
  );
}

const KEEP_SUB_OPEN_LABEL = 'Keep streams open';

/** A choice of this browser, not a setting of the box: it is never read-only. */
function KeepSubOpenRow() {
  const [keep, setKeep] = useKeepSubOpen();
  const noteId = useId();
  // What it costs is shown in the (i), and still read out with the switch.
  return (
    <Setting>
      <Switch
        labelPlacement="start"
        label={KEEP_SUB_OPEN_LABEL}
        checked={keep}
        describedBy={noteId}
        onChange={setKeep}
        after={<Info about={KEEP_SUB_OPEN_LABEL} text={KEEP_SUB_OPEN_INFO} />}
      />
      <span id={noteId} className="sr-only">
        {KEEP_SUB_OPEN_INFO}
      </span>
    </Setting>
  );
}

/**
 * A phone held upright: the grid without a timeline and one camera without the
 * other cameras' strip, unless this browser asks for them. The tablet and the desktop always show
 * both, whatever these say.
 */
function PhoneRows() {
  const [prefs, setPrefs] = useLivePrefs();
  return (
    // Two switches of this phone's layout, each a setting of its own.
    <>
      <SwitchLine
        label="Grid timeline"
        checked={prefs.gridTimeline}
        onChange={(checked) => {
          setPrefs({ gridTimeline: checked });
        }}
      />
      <SwitchLine
        label="Camera strip"
        checked={prefs.otherStrip}
        onChange={(checked) => {
          setPrefs({ otherStrip: checked });
        }}
      />
    </>
  );
}

/** The popover's width: the same as a toast's, so the longest switch line fits on one line. */
const OPTIONS_WIDTH_PX = 360;

const COARSE_QUERY = '(pointer: coarse)';
const viewportWidth = () => window.innerWidth;
const onResize = (onChange: () => void) => {
  window.addEventListener('resize', onChange);
  return () => {
    window.removeEventListener('resize', onChange);
  };
};

/** The grid's gap, for the estimate of the columns a phone can show when the page does not say. */
const ESTIMATE_GAP_PX = 8;

/**
 * The number Auto gives now, and the most columns this screen can show: the grid's own, when the
 * page passes them, else estimated from the window (its width as the grid's).
 */
function useColumnsNow(
  givenAuto: number | undefined,
  givenMost: number | undefined,
): { auto: number; most: number } {
  const width = useSyncExternalStore(onResize, viewportWidth);
  const landscapePhone = useMediaQuery(PHONE_LANDSCAPE_QUERY);
  const estimate = (choice: ColumnsChoice) =>
    columnsShown({
      viewportWidth: width,
      gridWidth: width,
      count: 6,
      choice,
      landscapePhone,
      gap: ESTIMATE_GAP_PX,
    });
  return { auto: givenAuto ?? estimate('auto'), most: givenMost ?? estimate(6) };
}

const columnsWords = (columns: number) =>
  `${String(columns)} ${columns === 1 ? 'column' : 'columns'}`;

/**
 * Columns (Task L7): Auto or 1 to 6, for All cameras and automatic views, kept by this browser.
 * A segmented control in a popover under a mouse; a list of finger-high rows in the sheet and on
 * any touch screen. Never read-only. On a phone the numbers it cannot show are off, with a note.
 */
function ColumnsRow({
  list,
  phone,
  auto,
  most,
}: {
  list: boolean;
  phone: boolean;
  auto: number;
  most: number;
}) {
  const [prefs, setPrefs] = useLivePrefs();
  const noteId = useId();
  const value = String(prefs.columns);
  const onChange = (next: string) => {
    setPrefs({ columns: parseColumnsChoice(next) });
  };
  const autoLabel = `Auto (${String(auto)})`;
  const capped = phone && most < 6;
  const off = (choice: ColumnsChoice) => capped && choice !== 'auto' && choice > most;
  const note = capped ? (
    <p id={noteId} className={styles.optionsNote}>
      A phone shows at most {columnsWords(most)}.
    </p>
  ) : null;
  if (list) {
    return (
      <Row label="Columns">
        <RadioGroupList
          label="Columns"
          describedBy={capped ? noteId : undefined}
          options={COLUMNS_CHOICES.map((choice) => ({
            value: String(choice),
            label: choice === 'auto' ? autoLabel : columnsWords(choice),
            disabled: off(choice),
          }))}
          value={value}
          onChange={onChange}
        />
        {note}
      </Row>
    );
  }
  return (
    <Row label="Columns">
      <SegmentedControl
        label="Columns"
        className={styles.columns}
        describedBy={capped ? noteId : undefined}
        options={COLUMNS_CHOICES.map((choice) => ({
          value: String(choice),
          label: choice === 'auto' ? autoLabel : String(choice),
          ariaLabel: choice === 'auto' ? undefined : columnsWords(choice),
          disabled: off(choice),
        }))}
        value={value}
        onChange={onChange}
      />
      {note}
    </Row>
  );
}

const THUMBS_CHOICES = [
  { value: 'left', label: 'Left' },
  { value: 'bottom', label: 'Bottom' },
];

const EVENTS_OPEN_LABEL = 'Events open their camera';

/**
 * What a press on an event of the grid does: opens its camera at the event (the default), or
 * keeps the grid and plays every camera from that moment. A choice of this browser.
 */
function EventsOpenRow() {
  const [prefs, setPrefs] = useLivePrefs();
  return (
    <SwitchLine
      label={EVENTS_OPEN_LABEL}
      checked={prefs.eventsOpenCamera}
      onChange={(checked) => {
        setPrefs({ eventsOpenCamera: checked });
      }}
      after={<Info about={EVENTS_OPEN_LABEL} text={EVENTS_OPEN_INFO} />}
    />
  );
}

/**
 * Where the other cameras sit beside one camera shown large: a column on the left (the default)
 * or a strip under the picture. A choice of this browser, like Columns. Only where the view lies
 * side by side and wider than 1300 px: stacked (a phone, a tablet held upright) and at 1300 px or
 * less they are a strip under the picture anyway.
 */
function ThumbsRow() {
  const [prefs, setPrefs] = useLivePrefs();
  return (
    <Row label="Other cameras">
      <SegmentedControl
        label="Other cameras"
        fill
        options={THUMBS_CHOICES}
        value={prefs.thumbs}
        onChange={(next) => {
          setPrefs({ thumbs: next === 'bottom' ? 'bottom' : 'left' });
        }}
      />
    </Row>
  );
}

/**
 * What the grid's timeline marks: nothing, or its cameras' events under one of
 * the filters the Events page lists (All events, Detections, then my filters), and
 * of which cameras. A choice of this browser. The camera tree is the shared one, ticked is shown;
 * the browser keeps the cameras left out, so a camera added later is marked until it is cleared.
 * The one-camera timeline follows the picker of its Feed tab.
 */
function TimelineEventsRow({
  cameras,
  onPick,
  pickRef,
}: {
  cameras: readonly CameraFilterCamera[];
  /** Opens the cameras' picker in the panel's place. */
  onPick: () => void;
  pickRef: Ref<HTMLButtonElement>;
}) {
  const [prefs, setPrefs] = useLivePrefs();
  const filters = useFilters();
  const TIMELINE_EVENTS_CHOICES = [
    { value: 'off', label: 'Off' },
    ...pickerOptions(filters.lists, prefs.events === 'off' ? 'detections' : prefs.events),
  ];
  return (
    <>
      <Row
        label="Timeline events"
        info="What the grid's timeline marks for its cameras: All events, every Detection (an object seen), or what one of your filters keeps, as the Events page lists them. The timeline of one camera follows its Feed tab."
      >
        <Select
          label="Timeline events"
          hideLabel
          options={TIMELINE_EVENTS_CHOICES}
          value={prefs.events}
          onChange={(event) => {
            setPrefs({ events: parseTimelineEvents(event.target.value) });
          }}
        />
      </Row>
      {/* Which cameras: one row that opens the picker, not a list in the stack. */}
      {prefs.events !== 'off' && cameras.length > 1 && (
        <SettingSummaryRow
          ref={pickRef}
          label="Cameras"
          value={camerasSummary(cameras, prefs.eventsHidden)}
          onOpen={onPick}
        />
      )}
    </>
  );
}

/**
 * The cameras the grid's timeline marks: the shared camera tree with its search, ticked is shown.
 * The browser keeps the cameras left out, so a camera added later is marked until it is cleared.
 */
function TimelineCamerasPicker({
  cameras,
  onClose,
}: {
  cameras: readonly CameraFilterCamera[];
  onClose: () => void;
}) {
  const [prefs, setPrefs] = useLivePrefs();
  const all = cameras.map((camera) => camera.id);
  const hidden = new Set(prefs.eventsHidden);
  const shown = all.filter((id) => !hidden.has(id));
  return (
    <SettingsPanel title="Cameras" onClose={onClose}>
      <CameraFilterGroup
        plain
        cameras={cameras}
        chosen={shown.length === all.length ? [] : shown}
        none={shown.length === 0 && all.length > 0}
        onChange={({ chosen, none }) => {
          const ticked = none ? [] : chosen.length === 0 ? all : chosen;
          setPrefs({ eventsHidden: all.filter((id) => !ticked.includes(id)) });
        }}
      />
    </SettingsPanel>
  );
}

/** A choice of a few as a column of rows the height of a finger: the touch form of a segmented control. */
function RadioGroupList({
  label,
  options,
  value,
  onChange,
  describedBy,
}: {
  label: string;
  options: readonly { value: string; label: string; disabled: boolean }[];
  value: string;
  onChange: (value: string) => void;
  describedBy?: string;
}) {
  const name = useId();
  return (
    <div
      role="radiogroup"
      aria-label={label}
      aria-describedby={describedBy}
      className={styles.choiceList}
    >
      {options.map((option) => (
        <Radio
          key={option.value}
          name={name}
          value={option.value}
          label={option.label}
          disabled={option.disabled}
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

interface BodyProps {
  settings: LiveSettings;
  readOnly: boolean;
  onChange: (path: GlobalLivePath, value: boolean | string) => void;
  /** A setting whose own save failed: its control is marked (README rule 23). */
  failureOf: (path: GlobalLivePath) => SaveFailure | null;
  bodyRef: Ref<HTMLDivElement>;
  /** Columns' form and numbers: a list in the sheet and on touch; off above the most on a phone. */
  columns: { list: boolean; phone: boolean; auto: number; most: number };
  /** Whether "Other cameras" has a say here: the one-camera view lies side by side. */
  thumbs: boolean;
  /** A phone held upright: "Grid timeline" and "Camera strip" (names as Preferences', 2026-12-02). */
  phoneUpright: boolean;
  /** The grid's cameras, for "Timeline events": absent where the grid's timeline is not shown. */
  timelineCameras?: readonly CameraFilterCamera[];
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
  failureOf,
  bodyRef,
  columns,
  thumbs,
  phoneUpright,
  timelineCameras,
  onMakeView,
}: BodyProps) {
  // The cameras' picker, in the stack's place; closing it gives the focus back to its row.
  const [picking, setPicking] = useState(false);
  const pickRef = useRef<HTMLButtonElement>(null);
  const returning = useRef(false);
  useEffect(() => {
    if (picking || !returning.current) return;
    returning.current = false;
    pickRef.current?.focus();
  }, [picking]);
  const closePicker = () => {
    returning.current = true;
    setPicking(false);
  };
  return (
    // The wrapper stays while the picker opens and closes: the read-only focus finds the dialog from it.
    <div ref={bodyRef}>
      {picking && timelineCameras ? (
        <TimelineCamerasPicker cameras={timelineCameras} onClose={closePicker} />
      ) : (
        <SettingsStack>
          <SettingsGroup title="This browser">
            <ColumnsRow {...columns} />
            {thumbs && <ThumbsRow />}
            {timelineCameras && (
              <TimelineEventsRow
                cameras={timelineCameras}
                pickRef={pickRef}
                onPick={() => {
                  setPicking(true);
                }}
              />
            )}
            {timelineCameras && <EventsOpenRow />}
            {phoneUpright && <PhoneRows />}
            <KeepSubOpenRow />
          </SettingsGroup>
          <SettingsGroup title="For everyone">
            <ForEveryone
              settings={settings}
              readOnly={readOnly}
              onChange={onChange}
              failureOf={failureOf}
            />
          </SettingsGroup>
          {onMakeView && (
            <p className={styles.optionsNote}>
              Need an exact wall?{' '}
              <Button variant="link" className={styles.optionsLink} onClick={onMakeView}>
                Make a view
              </Button>
            </p>
          )}
        </SettingsStack>
      )}
    </div>
  );
}

/** The box's settings, as Settings › General › Live view has them. */
function ForEveryone({
  settings,
  readOnly,
  onChange,
  failureOf,
}: Pick<BodyProps, 'settings' | 'readOnly' | 'onChange' | 'failureOf'>) {
  return (
    <>
      <Row label="Live quality">
        <SegmentedControl
          label="Live quality"
          fill
          options={QUALITY_CHOICES.map((choice) => ({ ...choice, disabled: readOnly }))}
          value={settings.quality}
          saveFailure={failureOf('liveview.quality')}
          onChange={(next) => {
            onChange('liveview.quality', next);
          }}
        />
        <OwnNote count={settings.overrides.quality} />
      </Row>
      <Row label="Labels">
        <SegmentedControl
          label="Labels"
          fill
          options={LABEL_CHOICES.map((choice) => ({ ...choice, disabled: readOnly }))}
          value={settings.labels}
          saveFailure={failureOf('liveview.labels')}
          onChange={(next) => {
            onChange('liveview.labels', next);
          }}
        />
      </Row>
      <Row label="Picture" info={FIT_INFO}>
        <SegmentedControl
          label="Picture"
          fill
          options={FIT_CHOICES.map((choice) => ({ ...choice, disabled: readOnly }))}
          value={settings.fit}
          saveFailure={failureOf('liveview.fit')}
          onChange={(next) => {
            onChange('liveview.fit', next);
          }}
        />
        <OwnNote count={settings.overrides.fit} />
      </Row>
      {/* The switches last, each a setting of its own, in the same rhythm. */}
      <SwitchLine
        label="Seamless tiles"
        checked={settings.seamless}
        disabled={readOnly}
        saveFailure={failureOf('liveview.seamless_tiles')}
        onChange={(next) => {
          onChange('liveview.seamless_tiles', next);
        }}
      />
      <SwitchLine
        label="Dim the picture while catching up"
        checked={settings.dim}
        disabled={readOnly}
        saveFailure={failureOf('liveview.dim_when_catching_up')}
        onChange={(next) => {
          onChange('liveview.dim_when_catching_up', next);
        }}
        after={<Info about="Dim the picture while catching up" text={DIM_INFO} />}
      />
      <SwitchLine
        label="Thumbnails follow the playback time"
        checked={settings.follow}
        disabled={readOnly}
        saveFailure={failureOf('liveview.thumbnails_follow_playback')}
        onChange={(next) => {
          onChange('liveview.thumbnails_follow_playback', next);
        }}
        after={<Info about="Thumbnails follow the playback time" text={FOLLOW_INFO} />}
      />
      {readOnly && (
        <p className={styles.optionsNote} role="status">
          {READ_ONLY_NOTE}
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
  // Wide enough that every switch's words, its (i) and the switch keep to one line.
  const width = Math.min(OPTIONS_WIDTH_PX, view.width - 16);
  const left = rect ? Math.max(8, Math.min(rect.left, view.width - width - 8)) : 8;
  // Under the button, but never lower than leaves room for a scrolling panel of 160 px. A button
  // in the lower half (the other cameras on the bottom) opens it upwards, over the button.
  const up = rect !== null && rect.top > view.height / 2;
  const top = up ? 8 : Math.max(8, Math.min(rect ? rect.bottom + 4 : 48, view.height - 160));
  const bottom = up ? view.height - rect.top + 4 : undefined;
  const maxHeight = up ? rect.top - 4 - 8 : view.height - top - 8;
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
        style={
          up
            ? { left, bottom, width, maxHeight, overflowY: 'auto' }
            : { left, top, width, maxHeight, overflowY: 'auto' }
        }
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
  /**
   * The most columns the grid can show now (`autoColumns` with the choice 6). On a phone, the
   * numbers above it are off, with a note. Without it, estimated from the window.
   */
  mostColumns?: number;
  /** Opens New view: "Need an exact wall? Make a view". The link is hidden without it. */
  onMakeView?: () => void;
  /** The grid's cameras, for "Timeline events" (the grid's timeline); absent elsewhere. */
  timelineCameras?: readonly CameraFilterCamera[];
}

/**
 * The live page's View options (grouped by Task L7): a sliders button that opens a
 * popover (a sheet on a phone and a tablet held upright) with how the grid looks.
 * - "This browser": Columns, where the other cameras sit beside one camera, what the grid's
 *   timeline marks, whether an event opens its camera, and keeping sub streams open: this screen's own choices, kept in the browser; anyone may change them.
 * - "For everyone": labels, dimming, the picture's fit, seamless tiles and the live quality. These
 *   are the global settings, the same as Settings › General › Live view; a change shows in the
 *   grid at once. A session that may not change global settings (the server refuses with 403)
 *   sees them read-only, with a note.
 */
export function ViewOptions({
  settings,
  className,
  autoColumns,
  mostColumns,
  onMakeView,
  timelineCameras,
}: ViewOptionsProps) {
  const [open, setOpen] = useState(false);
  /** Where the button was when it was pressed: the popover opens under it. */
  const [anchor, setAnchor] = useState<DOMRect | null>(null);
  const [readOnly, setReadOnly] = useState(false);
  const failures = useSaveFailures();
  const trigger = useRef<HTMLButtonElement>(null);
  const titleId = useId();
  const panelId = useId();
  const phone = useMediaQuery(PHONE_QUERY);
  // A phone held upright has its own two choices: the grid's timeline, and the strip over one camera.
  const phoneUpright = useMediaQuery(PHONE_UPRIGHT_QUERY);
  const stacked = useMediaQuery(STACKED_QUERY);
  const sheet = phone || stacked;
  // A touch screen that gets the popover (a phone held sideways, a tablet lying down) still gets
  // finger-high Columns choices.
  const coarse = useMediaQuery(COARSE_QUERY);
  // A phone held sideways shows the picture alone: no other cameras to place.
  const sideways = useMediaQuery(PHONE_LANDSCAPE_QUERY);
  // At 1300 px or less the other cameras are always on the bottom: no choice.
  const thumbsBottom = useMediaQuery(THUMBS_BOTTOM_QUERY);
  const now = useColumnsNow(autoColumns, mostColumns);

  const onChange = (path: GlobalLivePath, value: boolean | string) => {
    void settings.change(path, value).then((result: ChangeResult) => {
      if (result === 'saved') failures.succeed(path);
      else if (result === 'forbidden') setReadOnly(true);
      // The old value is back; the control says why (README rule 23), never a line.
      else failures.fail(path, LIVE_LABELS[path], result.failed);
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
      failureOf={failures.of}
      bodyRef={bodyRef}
      columns={{ list: sheet || coarse, phone, auto: now.auto, most: now.most }}
      thumbs={!sheet && !sideways && !thumbsBottom}
      phoneUpright={phoneUpright}
      {...(timelineCameras ? { timelineCameras } : {})}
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
      {failures.announcer}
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
