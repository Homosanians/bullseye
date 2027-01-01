import { Avatar } from '../components/Avatar';
import {
  Activity,
  Bell,
  BellOff,
  Camera,
  Cctv,
  Check,
  CircleCheckBig,
  CircleDashed,
  Clapperboard,
  Clock,
  CircleCheck,
  Cog,
  Film,
  Folder,
  HardDrive,
  Info,
  Mail,
  Network,
  Pause,
  Pencil,
  PowerOff,
  Save,
  Search,
  ServerCrash,
  Signal,
  SignalMedium,
  SignalZero,
  SlidersHorizontal,
  TriangleAlert,
  Unplug,
  Users,
  Video,
  VideoOff,
  X,
} from 'lucide-react';
import { TalkSettingsPanel } from '../audio/talk/TalkSettingsPanel';
import { useId, useMemo, useState, type ReactNode } from 'react';
import { ActionLinks, StatusText } from '../components/ActionLinks';
import { Badge } from '../components/Badge';
import { EmptyState } from '../components/EmptyState';
import { Button, useConfirmation } from '../components/Button';
import { CopyButton } from '../components/CopyButton';
import { ConnectionBar } from '../components/ConnectionBar';
import { ErrorBoundary } from '../components/ErrorBoundary';
import { LogsOff, Unreachable } from '../components/LoadFailure';
import { ConnectionContext, createConnection } from '../api/connection';
import { ErrorAlert } from '../screens/ErrorAlert';
import { NameChip } from '../components/NameChip';
import { Callout } from '../components/Callout';
import { ErrorBlock } from '../components/ErrorBlock';
import { StatusLine } from '../components/StatusLine';
import { Card } from '../components/Card';
import { Checkbox } from '../components/Checkbox';
import { CheckboxTree } from '../components/CheckboxTree';
import { Chip } from '../components/Chip';
import { ChipInput } from '../components/ChipInput';
import { Collapsible } from '../components/Collapsible';
import { FactList, FactRow } from '../components/FactRow';
import { IconTile } from '../components/IconTile';
import { CameraFilterGroup } from '../components/FilterColumn';
import type { CameraFilter } from '../components/cameraTree';
import { Group, Groups, Section } from '../components/Grouping';
import {
  Setting,
  SettingsGroup,
  SettingsPanel,
  SettingsStack,
  SettingSummaryRow,
} from '../components/SettingsStack';
import { camerasSummary } from '../screens/live/camerasSummary';
import { FlowPath, type FlowStage } from '../components/FlowPath';
import { Icon } from '../components/Icon';
import { InfoTip } from '../components/InfoTip';
import { NumberField } from '../components/NumberField';
import { usePictureBusy } from '../components/PictureBusy';
import { PressureStrip } from '../components/PressureStrip';
import { Radio, RadioGroup } from '../components/Radio';
import { SearchField } from '../components/SearchField';
import { SegmentedControl } from '../components/SegmentedControl';
import { ApiContext } from '../api/context';
import { PERMISSIONS, type FeedRow, type Me } from '../api/types';
import { FeedList } from '../feed/FeedList';
import { FeedPicker } from '../feed/FeedPicker';
import { FAKE_ALERTS, FAKE_NOW, fakeFeedBox } from '../feed/feedFakeBox';
import { feedEmptyWords } from '../feed/FeedPanel';
import { createApiClient } from '../api/client';
import { createMockControlPlane } from '../api/mock';
import { MeContext } from '../api/permissions';
import { CameraPlaces } from '../filters/CameraPlaces';
import type { Places } from '../filters/places';
import { FilterEditor } from '../filters/FilterEditor';
import { NoDeviceHint } from '../filters/NoDeviceHint';
import { DoDont } from './DoDont';
import { PushUnavailable } from '../screens/settings/NotificationsSection';
import notificationStyles from '../screens/settings/notifications.module.css';
import { SortableList } from '../components/SortableList';
import { DurationField, formatDuration, LONG_DURATION_UNITS } from '../components/DurationField';
import { KindGlyphSlot } from '../events/EventGlyph';
import { filterLists, type FilterLists } from '../filters/useFilters';
import { SubscriptionForm } from '../filters/SubscriptionForm';
import { SwitchRow } from '../filters/SettingRows';
import notificationsTabStyles from '../screens/events/notificationsTab.module.css';
import { ZoneClock } from '../screens/zoneClock';
import type { FeedChoice } from '../feed/feedChoice';
import { Select, SelectField } from '../components/Select';
import { cx } from '../components/cx';
import { MenuButton } from '../components/MenuButton';
import { ConfirmAction } from '../components/ConfirmDialog';
import {
  SettingGroup,
  SettingNote,
  SettingRow,
  SettingRowsSkeleton,
  SettingSubheading,
} from '../components/SettingRow';
import { KeyValueList } from '../components/SidePanel';
import { AloneOrSome, AloneOrSomeCell, Checklist, SettingCell } from '../screens/settings/fields';
import { useWake } from '../screens/settings/DetectionSettings';
import { RankedList } from '../components/RankedList';
import { Severity } from '../components/Severity';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { Slider } from '../components/Slider';
import { StatusDot } from '../components/StatusDot';
import { Switch } from '../components/Switch';
import { BracketGroup } from '../components/BracketGroup';
import { CellStack } from '../components/CellStack';
import { Table, type TableColumn } from '../components/Table';
import { Tabs } from '../components/Tabs';
import { ToggleChip } from '../components/ToggleChip';
import { ChartCrosshair, TimeChart } from '../components/TimeChart';
import { TextInput } from '../components/TextInput';
import { Toast, ToastRow } from '../components/Toast';
import { UsageBar } from '../components/UsageBar';
import { StillImage } from '../search/StillImage';
import { mockStillFetch } from '../search/mockStills';
import { StillLoader, StillLoaderContext } from '../search/stills';
import { formatClock, type BoxFormat } from '../time/boxTime';
import { EventGlyph, KindPictureBadge } from '../events/EventGlyph';
import { DRAWN_SOURCES, kindLook, knownKinds } from '../events/eventKinds';
import { sourceDrawn } from '../events/eventWords';
import { CameraHoverTable } from '../screens/settings/StorageOverview';
import { cameraFootage } from '../screens/settings/storageSegments';
import type { SavedFilter, StreamEstimate, Zone } from '../api/types';
import styles from './designSystem.module.css';
import { PictureSwapSpecimen } from './PictureSwapSpecimen';
import { PlayerControlsSpecimen } from './PlayerControlsSpecimen';
import { InfoTipAreaSpecimen, ReplayPanelSpecimen, ReplaySpecimen } from './ReplaySpecimen';
import {
  CaseClipHeadSpecimen,
  CaseClipQualitySpecimen,
  CaseClipsSpecimen,
} from './CaseClipsSpecimen';
import { CasePlayerSpecimen } from './CasePlayerSpecimen';
import { UserFeaturesSpecimen } from './UserFeaturesSpecimen';
import { InfoBesideSpecimen } from './InfoBesideSpecimen';
import { LiveGridFillSpecimen } from './LiveGridFillSpecimen';
import { LiveStepSpecimen } from './LiveStepSpecimen';
import { CameraPickerSpecimen } from './CameraPickerSpecimen';
import { FitSpecimen } from './FitSpecimen';
import { ModalActionsSpecimen } from './ModalActionsSpecimen';
import { ThemeMenuSpecimen } from './ThemeMenuSpecimen';
import { TopBarOrderSpecimen } from './TopBarOrderSpecimen';
import { DeletedCamerasSpecimen } from './DeletedCamerasSpecimen';
import { CameraSwipeSpecimen } from './CameraSwipeSpecimen';
import { StreamFallbackSpecimen } from './StreamFallbackSpecimen';
import { TrickPlaySpecimen } from './TrickPlaySpecimen';
import { Tier2Specimen } from './Tier2Specimen';
import {
  ChoiceInlineWideSpecimen,
  ChoiceRowNoChevronSpecimen,
  SettingRowKindsSpecimen,
} from './SettingRowKindsSpecimen';
import {
  RetentionGridProblemSpecimen,
  RetentionGlobalChoiceSpecimen,
  RetentionGridSpecimen,
  RetentionNumbersSpecimen,
  RetentionKnobsSpecimen,
  RetentionOrderSpecimen,
  RetentionScreenSpecimen,
  RetentionTimelineSpecimen,
} from './RetentionGridSpecimen';
import { AiLoadSpecimen } from './AiLoadSpecimen';
import { HealthProblemsSpecimen } from './HealthProblemsSpecimen';
import { ModeButtonSpecimen, ModeScheduleSpecimen } from './ModeButtonSpecimen';
import {
  ModeConditionSpecimen,
  ModeFiltersSpecimen,
  SuggestedSetupSpecimen,
} from './ModeFiltersSpecimen';
import { ModeAutotrackSpecimen, ModeCaptionSpecimen } from './ModeAutotrackSpecimen';
import { ApiTokensSpecimen } from './ApiTokensSpecimen';
import { DevicePhoneRowsSpecimen } from './DevicePhoneRowsSpecimen';
import { HealthStripSpecimen } from './HealthStripSpecimen';
import { UpdatesSpecimen } from './UpdatesSpecimen';
import { BeyondPresetSpecimen, JurisdictionSpecimen } from './JurisdictionSpecimen';
import { LowQualitySpecimen } from './LowQualitySpecimen';
import { ResultRingSpecimen } from './ResultRingSpecimen';
import { StillFallbackSpecimen } from './StillFallbackSpecimen';
import { TurnedEventSpecimen } from './TurnedEventSpecimen';
import { AutotrackSpecimen } from './AutotrackSpecimen';
import { ZonesSpecimen } from './ZonesSpecimen';
import { PrivacyMaskSpecimen } from './PrivacyMaskSpecimen';
import { PhonePlayerSpecimen } from './PhonePlayerSpecimen';
import { PtzStepsSpecimen } from './PtzStepsSpecimen';
import { NoWayHomeSpecimen } from './NoWayHomeSpecimen';
import { PtzNotSeenSpecimen, PtzSwitchSpecimen } from './PtzSwitchSpecimen';
import { SectionTabsSpecimen } from './SectionTabsSpecimen';
import {
  HairlineSpecimen,
  LabelBudgetSpecimen,
  TitleCountSpecimen,
  SurfaceRadiusSpecimen,
  TouchTargetSpecimen,
  ZeroCountSpecimen,
} from './ConsistencySpecimen';
import { DeletedFootageSpecimen } from './DeletedFootageSpecimen';
import { NamedConditionSpecimen } from './NamedConditionSpecimen';
import { RemoveCameraFootageSpecimen } from './RemoveCameraFootageSpecimen';
import {
  CameraBlockSpecimen,
  CamerasThatDifferSpecimen,
  ModuleHomeSpecimen,
  ModuleSharedSpecimen,
  ModuleSwitchReachSpecimen,
  ScorePercentSpecimen,
} from './ModuleTabSpecimen';
import { FollowPickSpecimen, FollowSpecimen, FollowStuckSpecimen } from './FollowSpecimen';

/** One saved filter of the specimens: mine (private) or an admin's (public, Shared). */
function dsFilter(id: string, name: string, visibility: 'private' | 'public'): SavedFilter {
  return {
    id,
    name,
    visibility,
    builtIn: null,
    ownerUserId: visibility === 'private' ? 'ds' : null,
    createdBy: 'ds',
    conditions: { version: 1, all: [] },
    revision: 1,
    created: '',
    updated: '',
    hiddenCameras: 0,
    group: visibility === 'private' ? 'mine' : 'shared',
  };
}
const DS_FILTER = dsFilter('street', 'No street', 'private');
/**
 * The pickers list the filters as the Events page does, in the one grouping: System, Mine,
 * Shared. "Bullseye detections, footage kept" is pinned, and stays in Shared all the same.
 */
const DS_LISTS: FilterLists = {
  ...filterLists({
    loaded: true,
    failed: false,
    filters: [
      DS_FILTER,
      dsFilter('dune', 'Dune', 'private'),
      dsFilter('footage', 'Bullseye detections, footage kept', 'public'),
      dsFilter('alarms', 'Camera alarms', 'public'),
    ],
    others: [],
    places: [{ filterId: 'footage', position: 0, pinned: true, hidden: false }],
  }),
};
/** A saved filter of some cameras, for the one-camera feed's specimen. */
const dsCameraFilter = (id: string, name: string, cameras: string[]): SavedFilter => ({
  ...dsFilter(id, name, 'private'),
  conditions: { version: 1, all: [{ kind: 'camera', include: cameras, leaveOut: [] }] },
});
/** Pantry's feed: Dune's filter leaves Pantry out, so it is not listed. */
const DS_CAMERA_LISTS: FilterLists = {
  ...filterLists({
    loaded: true,
    failed: false,
    filters: [
      dsCameraFilter('dune', 'Dune', ['dune']),
      dsCameraFilter('pantry', 'Pantry cars', ['pantry']),
      dsFilter('alarms', 'Camera alarms', 'public'),
    ],
    others: [],
    places: [],
  }),
};
/** Pantry's feed as it was: every filter offered, the remembered Dune chosen, nothing shown. */
const DS_CAMERA_BAD = [
  'All events',
  'Detections',
  'Dune (chosen)',
  'Pantry cars',
  'Camera alarms',
  "Pantry's events hidden",
];
/** The unsorted picker the owner saw (2026-11-08): drawn as it was, for the Don't. */
const DS_UNSORTED = [
  'Bullseye detections, footage kept',
  'Camera alarms',
  'All events',
  'Detections',
  'No street',
  'Dune',
];

function sampleStream(
  cameraId: string,
  stream: 'main' | 'sub',
  usedBytes: number,
  eventUsedBytes: number | null,
): StreamEstimate {
  return {
    cameraId,
    stream,
    budgetBytes: usedBytes,
    usedBytes,
    bytesPerDay: null,
    estimatedDays: null,
    oldest: null,
    settled: false,
    eventUsedBytes,
  };
}

/** The by-camera popover's sample: five cameras, the largest three shown, then the line to the rest. */
const HOVER_SAMPLE = cameraFootage(
  {
    limitBytes: 4,
    usedBytes: 2.15,
    filesystemBytes: 4,
    reachDays: null,
    totalDays: 30,
    limitedByFreeSpace: false,
    strategy: 'space',
    deletedCameras: [],
    streams: (
      [
        ['dune', 0.8, 0.35, 0.08, 0.04],
        ['yard', 0.4, 0.1, 0.03, null],
        ['porch', 0.3, 0.1, null, null],
        ['gantry', 0.2, 0.05, null, null],
        ['gate', 0.1, 0.05, null, null],
      ] as const
    ).flatMap(([id, main, sub, high, low]) => [
      sampleStream(id, 'main', main, high),
      sampleStream(id, 'sub', sub, low),
    ]),
  },
  new Map([
    ['dune', 'Dune'],
    ['yard', 'Yard'],
    ['porch', 'Porch'],
    ['gantry', 'Gantry'],
    ['gate', 'Gate'],
  ]),
);

/*
 * The design system as a page: every token read live from tokens.css and every component drawn
 * by its own code, in both themes. Built into design-system/index.html (npm run ds:build), so it
 * opens from the folder with a double click. Rules are in design-system/*.md; this page shows them.
 */

type Theme = 'system' | 'light' | 'dark';

function useTheme(): [Theme, (theme: Theme) => void] {
  // index.html starts dark: the owner's main reference.
  const [theme, setTheme] = useState<Theme>('dark');
  const choose = (next: Theme) => {
    const root = document.documentElement;
    if (next === 'system') delete root.dataset.theme;
    else root.dataset.theme = next;
    setTheme(next);
  };
  return [theme, choose];
}

/** A token's value as the browser resolves it now, so the page follows the theme. */
function useTokenValues(names: readonly string[], theme: Theme): Record<string, string> {
  // The theme is set on <html> before the render that reads it.
  return useMemo(() => {
    const style = getComputedStyle(document.documentElement);
    return Object.fromEntries(names.map((name) => [name, style.getPropertyValue(name).trim()]));
    // eslint-disable-next-line react-hooks/exhaustive-deps -- read again when the theme changes
  }, [names, theme]);
}

const COLOURS: readonly { group: string; names: readonly string[] }[] = [
  {
    group: 'Surfaces, back to front',
    names: [
      '--color-surface-page',
      '--color-surface-raised',
      '--color-surface-menu',
      '--color-surface-bar',
      '--color-surface-control',
      '--color-surface-chip',
      '--color-surface-hover',
      '--color-surface-selected',
      '--color-surface-pill',
    ],
  },
  {
    group: 'Text',
    names: [
      '--color-text-primary',
      '--color-text-secondary',
      '--color-text-tertiary-small',
      '--color-text-placeholder',
      '--color-text-accent',
      '--color-text-success',
      '--color-text-warning',
      '--color-text-danger',
    ],
  },
  {
    group: 'Lines',
    names: ['--color-border', '--color-border-control', '--color-focus-ring'],
  },
  {
    group: 'Accent and action',
    names: [
      '--color-accent',
      '--color-accent-fill',
      '--color-accent-hover',
      '--color-accent-subtle',
      '--color-danger-fill',
    ],
  },
  {
    group: 'Status: dots, icons, fills',
    names: [
      '--color-status-success',
      '--color-status-info',
      '--color-status-warning',
      '--color-status-danger',
      '--color-status-neutral',
    ],
  },
  {
    group: 'Callouts and states',
    names: [
      '--color-surface-warning',
      '--color-surface-danger',
      '--color-surface-offline',
      '--color-skeleton',
      '--color-scrollbar',
    ],
  },
  {
    group: 'Data series',
    names: [
      '--color-series-1',
      '--color-series-2',
      '--color-series-3',
      '--color-series-4',
      '--color-series-5',
    ],
  },
  {
    group: 'Over a picture',
    names: ['--color-thumb-overlay', '--color-scrim', '--color-surface-inverse'],
  },
];

const ALL_COLOURS = COLOURS.flatMap((group) => group.names);
const SPACES = [
  '--space-0-5',
  '--space-1',
  '--space-1-5',
  '--space-2',
  '--space-3',
  '--space-4',
  '--space-5',
  '--space-6',
  '--space-8',
  '--space-10',
  '--space-under-title',
] as const;
const SIZES = [
  '--size-control-sm',
  '--size-control',
  '--size-menu-item',
  '--size-touch',
  '--size-setting-row',
] as const;
const RADII = ['--radius-control', '--radius-card', '--radius-round'] as const;
const SHADOWS = [
  '--shadow-pill',
  '--shadow-popover',
  '--shadow-toast',
  '--shadow-panel',
  '--shadow-modal',
] as const;
const LAYERS = [
  '--z-sticky',
  '--z-docked',
  '--z-popup',
  '--z-menu',
  '--z-panel',
  '--z-toast',
  '--z-overlay',
  '--z-float',
  '--z-fullscreen',
] as const;
const MOTIONS = ['--motion-fast', '--motion-base', '--motion-slow'] as const;
const TOKENS = [...ALL_COLOURS, ...SPACES, ...SIZES, ...RADII, ...SHADOWS, ...LAYERS, ...MOTIONS];

/** A module's specimen block (`web/src/modules/<id>/specimens.tsx`): its anchor, title, rule and drawing. */
interface ModuleSpecimen {
  id: string;
  title: string;
  rule: string;
  draw: () => ReactNode;
}

/** The modules' own specimens (their screens' rows and dialogs), found by file: the core names no module. */
const MODULE_SPECIMENS: readonly ModuleSpecimen[] = Object.values(
  import.meta.glob<{ SPECIMENS: readonly ModuleSpecimen[] }>('../modules/*/specimens.tsx', {
    eager: true,
  }),
).flatMap((module) => module.SPECIMENS);

const NAV: readonly { group: string; items: readonly [string, string][] }[] = [
  {
    group: 'Foundations',
    items: [
      ['colour', 'Colour'],
      ['type', 'Type'],
      ['spacing', 'Spacing and grouping'],
      ['sizes', 'Sizes and radii'],
      ['elevation', 'Elevation and blur'],
      ['layers', 'Layers'],
      ['motion', 'Motion'],
      ['icons', 'Icons'],
      ['event-kinds', 'Event kinds'],
      ['layout', 'Layout and breakpoints'],
    ],
  },
  {
    group: 'Components',
    items: [
      ['atoms', 'Atoms'],
      ['molecules', 'Molecules'],
      ['organisms', 'Organisms'],
    ],
  },
  {
    group: 'Patterns',
    items: [
      ['settings', 'Settings card'],
      ['options', 'Options panel'],
      ['analysis-budget', 'Background analysis and re-analysis'],
      ['autotrack', 'Autotrack settings'],
      ['zones', 'Zones and masks'],
      ['feed', 'Feed'],
      ['player-controls', 'Player controls'],
      ['analysis-replay', 'Analysis replay'],
      ['analysis-replay-panel', 'Analysis replay panel'],
      ['phone-row', "One camera's phone row"],
      ['stream-fallback', 'Stream fallback'],
      ['live-step-back', 'Step back from live'],
      ['camera-swipe', 'Swipe between cameras'],
      ['camera-picker', 'Camera picker'],
      ['live-grid-tiles', 'Live grid tiles'],
      ['case-clips', "A case's clips"],
      ['case-clip-head', "A case clip's head"],
      ['case-player', "A case's player"],
      ['content-fits', 'Content fits its container'],
      ['info-beside', 'An (i) beside what it explains'],
      ['picture-swap', 'Picture swap'],
      ['trick-play', 'Drag preview'],
      ['alert-rules', 'Alert rules'],
      ['feedback', 'Feedback'],
      ['error-messages', 'Error messages'],
      ...MODULE_SPECIMENS.map((specimen): [string, string] => [specimen.id, specimen.title]),
    ],
  },
];

function Block({
  id,
  title,
  rule,
  children,
}: {
  id: string;
  title: string;
  rule: string;
  children: ReactNode;
}) {
  return (
    <section id={id} className={styles.section} aria-labelledby={`${id}-title`}>
      <h2 id={`${id}-title`} className={styles.sectionTitle}>
        {title}
      </h2>
      <p className={styles.rule}>{rule}</p>
      {children}
    </section>
  );
}

/** Every kind's pictogram under each source that draws it: alone, small and in a mark's pill. */
function KindSpecimen() {
  const rows = [
    ...DRAWN_SOURCES.flatMap((source) => knownKinds(source).map((kind) => kindLook(source, kind))),
    kindLook('onvif_profile_t', 'vendor.Unknown'),
  ];
  return (
    <div className={styles.kindSpecimen}>
      {rows.map((look) => (
        <div key={`${look.source}.${look.kind}`} className={styles.kindSpecimenRow}>
          <span>{look.known ? look.label : 'Unknown kind'}</span>
          <span className={styles.caption}>{sourceDrawn(look.source)}</span>
          <span className={styles.kindSpecimenGlyphs}>
            <EventGlyph look={look} />
            <EventGlyph look={look} small />
            <span className={styles.kindSpecimenPill}>
              <EventGlyph look={look} small={look.quiet} />
            </span>
            <span className={styles.kindSpecimenPicture}>
              <KindPictureBadge source={look.source} kind={look.kind} />
            </span>
          </span>
        </div>
      ))}
    </div>
  );
}

/** The modules' specimens, each its block, their pictures from the demo box's stills. */
function ModuleSpecimens() {
  const loader = useMemo(() => new StillLoader({ fetch: mockStillFetch }), []);
  return (
    <StillLoaderContext value={loader}>
      {MODULE_SPECIMENS.map((specimen) => (
        <Block key={specimen.id} id={specimen.id} title={specimen.title} rule={specimen.rule}>
          {specimen.draw()}
        </Block>
      ))}
    </StillLoaderContext>
  );
}

function Sub({ children }: { children: string }) {
  return <h3 className={styles.sub}>{children}</h3>;
}

export function DesignSystemPage() {
  const [theme, setTheme] = useTheme();
  const values = useTokenValues(TOKENS, theme);
  const value = (name: string) => values[name] ?? '';

  return (
    <div className={styles.shell}>
      <nav className={styles.nav} aria-label="Design system">
        <div className={styles.brand}>Bullseye design system</div>
        {NAV.map((group) => (
          <div key={group.group}>
            <div className={styles.navGroup}>{group.group}</div>
            {group.items.map(([id, label]) => (
              <a key={id} href={`#${id}`} className={styles.navLink}>
                {label}
              </a>
            ))}
          </div>
        ))}
      </nav>
      <main className={styles.main}>
        <header className={styles.head}>
          <h1 className={styles.title}>Design system</h1>
          <div className={styles.headEnd}>
            <SegmentedControl
              label="Theme"
              options={[
                { value: 'system', label: 'System' },
                { value: 'light', label: 'Light' },
                { value: 'dark', label: 'Dark' },
              ]}
              value={theme}
              onChange={setTheme}
            />
          </div>
          <p className={styles.lead}>
            Every value on this page is read from tokens.css and every component is drawn by the
            app&rsquo;s own code. The rules are in the Markdown files beside this page.
          </p>
        </header>

        <Block
          id="colour"
          title="Colour"
          rule="Pick by role, never by look. Text passes 4.5:1, edges and dots 3:1, in both themes."
        >
          {COLOURS.map((group) => (
            <div key={group.group}>
              <Sub>{group.group}</Sub>
              <div className={styles.grid}>
                {group.names.map((name) => (
                  <div key={name} className={styles.swatch}>
                    <span className={styles.chip} style={{ background: `var(${name})` }} />
                    <span className={styles.swatchText}>
                      <span className={styles.swatchName} title={name}>
                        {name.replace('--color-', '')}
                      </span>
                      <span className={styles.caption}>{value(name)}</span>
                    </span>
                  </div>
                ))}
              </div>
            </div>
          ))}
        </Block>

        <Block
          id="type"
          title="Type"
          rule="Lato. Two sizes for the interface (14 and 12), two weights. Larger only for a panel title or a figure read at a glance."
        >
          {(
            [
              ['Readout: readout / bold', 'readout', 'bold', 'primary', '12 cameras'],
              ['Panel title: lg / bold', 'lg', 'bold', 'primary', 'Recording'],
              ['Title: md / bold', 'md', 'bold', 'primary', 'What to notify'],
              ['Body: md / regular', 'md', 'regular', 'secondary', 'Footage is kept for 30 days.'],
              ['Label: md / regular', 'md', 'regular', 'secondary', 'Live quality'],
              ['Section heading: sm / bold', 'sm', 'bold', 'tertiary-small', 'For everyone'],
              ['Small: sm / regular', 'sm', 'regular', 'tertiary-small', 'Read at 12:03'],
            ] as const
          ).map(([role, size, weight, colour, sample]) => (
            <div key={role} className={styles.typeRow}>
              <span className={styles.caption}>{role}</span>
              <span
                style={{
                  fontSize: `var(--font-size-${size})`,
                  lineHeight: `var(--line-height-${size})`,
                  fontWeight: `var(--font-weight-${weight})`,
                  color: `var(--color-text-${colour})`,
                }}
              >
                {sample}
              </span>
            </div>
          ))}
        </Block>

        <Block
          id="spacing"
          title="Spacing and grouping"
          rule="4 px base. Inside a group --space-row (4); between groups --space-group (20); a section heading 8 over its first group; a dialog's content --space-under-title under its title. Screens set no margins of their own."
        >
          {SPACES.map((name) => (
            <div key={name} className={styles.scaleRow}>
              <span className={styles.mono}>
                {name}: {value(name)}
              </span>
              <span className={styles.bar} style={{ width: `var(${name})` }} />
            </div>
          ))}
        </Block>

        <Block
          id="sizes"
          title="Sizes and radii"
          rule="Controls are 32 px with a mouse and 44 px on touch: the tokens change, the layouts do not. Never fix a height in px."
        >
          <div className={styles.row}>
            {SIZES.map((name) => (
              <div
                key={name}
                className={styles.box}
                style={{ height: `var(${name})`, padding: '0 var(--space-3)' }}
              >
                {name.replace('--size-', '')}: {value(name)}
              </div>
            ))}
          </div>
          <Sub>Radii</Sub>
          <div className={styles.row}>
            {RADII.map((name) => (
              <div key={name} className={styles.stack} style={{ gap: 'var(--space-1)' }}>
                <span className={styles.radius} style={{ borderRadius: `var(${name})` }} />
                <span className={styles.caption}>{name.replace('--radius-', '')}</span>
              </div>
            ))}
          </div>
        </Block>

        <Block
          id="elevation"
          title="Elevation and blur"
          rule="Cards are flat: a border on a raised surface. Only what floats has a shadow. Blur only on chrome over a picture."
        >
          <div className={styles.grid}>
            {SHADOWS.map((name) => (
              <div key={name} className={styles.elevation} style={{ boxShadow: `var(${name})` }}>
                {name.replace('--shadow-', '')}
              </div>
            ))}
          </div>
          <Sub>Chrome over a picture</Sub>
          <div className={styles.picture}>
            <span className={styles.overlayChrome}>
              <StatusDot tone="success" /> Gate, live
            </span>
            <span className={styles.overlayChrome}>thumb-overlay + blur-chrome</span>
          </div>
        </Block>

        <Block
          id="layers"
          title="Layers"
          rule="One ladder for whatever lies over the page. A component's own stacking stays under 20."
        >
          {LAYERS.map((name) => (
            <div key={name} className={styles.scaleRow}>
              <span className={styles.mono}>{name}</span>
              <span className={styles.caption}>{value(name)}</span>
            </div>
          ))}
        </Block>

        <Block
          id="motion"
          title="Motion"
          rule="Short and optional. Fast for a state in place, base for appearing, slow for travelling. Hover grows, never pulses. Reduced motion: no travel."
        >
          <MotionDemo values={values} />
        </Block>

        <Block
          id="icons"
          title="Icons"
          rule="Lucide through Icon, stroke 1.25, currentColor. 20 px; 24 in the rail; 16 and 12 inline. An icon alone has a name and a tooltip."
        >
          <div className={styles.icons}>
            {[
              Video,
              Camera,
              Bell,
              Mail,
              Search,
              SlidersHorizontal,
              HardDrive,
              Folder,
              Cog,
              Info,
            ].map((glyph, index) => (
              <Icon key={index} icon={glyph} />
            ))}
          </div>
        </Block>

        <Block
          id="event-kinds"
          title="Event kinds"
          rule="One conventional pictogram per kind, 16 px in the kind's tone (plain motion 14), never filled, with nothing beside it: the source is said in words. Before the kind's name in every list (Detections, the event types, Search's filter); on a picture, a badge at its top left on the translucent overlay, in white. Switch the theme to see both."
        >
          <KindSpecimen />
        </Block>

        <Block
          id="layout"
          title="Layout and breakpoints"
          rule="Three layouts, five tiers. Numbers live in breakpoints.ts; a sheet repeats them and a test refuses any other."
        >
          <table className={styles.table}>
            <thead>
              <tr>
                <th>Tier</th>
                <th>Width</th>
                <th>Navigation</th>
                <th>What changes</th>
              </tr>
            </thead>
            <tbody>
              {[
                ['Phone', '< 600', 'Bottom bar', 'One column, sheets, 44 px targets'],
                ['Tablet', '600 – 1023', 'Icon rail', 'Panels are modal, rows compact'],
                ['Laptop', '1024 – 1439', 'Rail', 'Panels dock from 1230'],
                ['Desktop', '1440 – 1919', 'Rail', 'The reference size'],
                ['TV / wall', '≥ 1920, 4K ≥ 2560', 'Rail', 'Live grid 4 and 5 columns'],
              ].map((row) => (
                <tr key={row[0]}>
                  {row.map((cell) => (
                    <td key={cell}>{cell}</td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </Block>

        <Atoms />
        <Molecules />
        <Organisms />
        <SettingsPattern />
        <SettingRowKindsPattern />
        <ChoiceRowNoChevronPattern />
        <ChoiceInlineWidePattern />
        <RetentionGridPattern />
        <SettingsTablePattern />
        <SectionTabsPattern />
        <EventTypesPattern />
        <CheckboxListsPattern />
        <ModulesPattern />
        <AnalysisBudgetPattern />
        <AiLoadPattern />
        <TimeAxisPattern />
        <HealthProblemsPattern />
        <HealthStripPattern />
        <UpdatesPattern />
        <JurisdictionPattern />
        <TopBarOrderPattern />
        <ModeButtonPattern />
        <ThemeMenuPattern />
        <HairlinePattern />
        <TouchTargetPattern />
        <ZeroCountPattern />
        <LabelBudgetPattern />
        <TitleCountPattern />
        <SurfaceRadiusPattern />
        <ContentFitsPattern />
        <ModalActionsPattern />
        <ModeSchedulePattern />
        <ModeAutotrackPattern />
        <ModeCaptionPattern />
        <ModeConditionPattern />
        <ListConditionPattern />
        <NameConditionPattern />
        <ModeFiltersPattern />
        <SuggestedSetupPattern />
        <ApiTokensPattern />
        <AutotrackPattern />
        <ZonesPattern />
        <PrivacyMaskPattern />
        <PtzStepsPattern />
        <NoWayHomePattern />
        <PtzSwitchPattern />
        <OptionsPattern />
        <FeedPattern />
        <ResultRingPattern />
        <TurnedEventPattern />
        <FiltersPattern />
        <FiltersDoDontPattern />
        <NotificationsTabPattern />
        <NotificationsDeliveryPattern />
        <PlayerControlsPattern />
        <AnalysisReplayPattern />
        <AnalysisReplayPanelPattern />
        <PhoneRowPattern />
        <StreamFallbackPattern />
        <FollowPattern />
        <LiveStepPattern />
        <LowQualityPattern />
        <StillFallbackPattern />
        <CameraSwipePattern />
        <CameraPickerPattern />
        <LiveGridFillPattern />
        <CaseClipsPattern />
        <CaseClipHeadPattern />
        <CasePlayerPattern />
        <UserFeaturesPattern />
        <InfoBesidePattern />
        <PictureSwapPattern />
        <TrickPlayPattern />
        <TalkPattern />
        <FeedbackPattern />
        <ErrorMessagesPattern />
        <ModuleSpecimens />
      </main>
    </div>
  );
}

function MotionDemo({ values }: { values: Record<string, string> }) {
  const [on, setOn] = useState(false);
  return (
    <div className={styles.stack}>
      <div>
        <Button
          onClick={() => {
            setOn((was) => !was);
          }}
        >
          Play
        </Button>
      </div>
      {MOTIONS.map((name) => (
        <div key={name} className={styles.scaleRow}>
          <span className={styles.mono}>
            {name}: {values[name] ?? ''}
          </span>
          <div className={styles.motionTrack} data-on={on ? '' : undefined}>
            <span className={styles.motionDot} style={{ transitionDuration: `var(${name})` }} />
          </div>
        </div>
      ))}
    </div>
  );
}

function Atoms() {
  const [on, setOn] = useState(true);
  const [off, setOff] = useState(false);
  const [wake, setWake] = useState<string[]>(['person', 'vehicle']);
  const [checked, setChecked] = useState(true);
  const [radio, setRadio] = useState('days');
  const [slider, setSlider] = useState(60);
  const [number, setNumber] = useState('30');
  const saving = useConfirmation();
  return (
    <Block
      id="atoms"
      title="Atoms"
      rule="The smallest parts. One primary button per view; a secondary always shows its edge."
    >
      <Sub>Buttons</Sub>
      <div className={styles.panel}>
        <div className={styles.row}>
          <Button variant="primary">Add camera</Button>
          <Button>Cancel</Button>
          <Button variant="text">Not now</Button>
          <Button variant="link">Open in timeline</Button>
          <Button variant="linkDanger">Remove</Button>
          <Button variant="destructive">Remove camera</Button>
          <Button icon aria-label="Rename" title="Rename">
            <Icon icon={Pencil} />
          </Button>
          <Button variant="primary" disabled>
            Save
          </Button>
          <Button
            variant="primary"
            confirmed={saving.confirmed}
            onClick={() => {
              saving.confirm('Saved');
            }}
          >
            Save
          </Button>
          <span className={styles.caption}>The last one: press it.</span>
        </div>
      </div>
      <Sub>Copy</Sub>
      <div className={styles.panel}>
        <div className={styles.row}>
          <CopyButton
            variant="primary"
            text="https://192.0.2.10/#/invite/example"
            aria-label="Copy invite link"
          />
          <CopyButton icon variant="text" text="3F:1A:9C" aria-label="Copy fingerprint" />
          <span>
            Pass this link on to <NameChip name="Ann Lee" />.
          </span>
          <span className={styles.caption}>
            Press them: a check and Copied in place for a moment, at the same width.
          </span>
        </div>
      </div>
      <Sub>Fields</Sub>
      <div className={styles.panel}>
        <div className={styles.grid}>
          <TextInput label="Name" defaultValue="Gate" />
          <TextInput
            label="Address"
            variant="outline"
            defaultValue="192.0.2"
            error="Enter a complete address"
          />
          <SearchField />
          <NumberField label="Days kept" value={number} onChange={setNumber} unit="days" />
          <Select
            label="Time zone"
            options={[
              { value: 'utc', label: 'UTC' },
              { value: 'berlin', label: 'Europe/Berlin' },
            ]}
          />
          <Select
            label="Who sees it"
            variant="quiet"
            leadingIcon={Users}
            options={[
              { value: 'public', label: 'Everyone' },
              { value: 'private', label: 'Only me' },
            ]}
          />
          <MenuButton
            text
            label="Add condition"
            menuLabel="Conditions to add"
            align="start"
            options={[
              { value: 'sources', label: 'Sources' },
              { value: 'schedule', label: 'Schedule' },
            ]}
            onChoose={() => undefined}
          />
          <ConfirmAction
            label="Delete filter"
            title="Delete Gate?"
            confirmLabel="Delete"
            destructive
            onConfirm={() => new Promise((done) => setTimeout(done, 800))}
          >
            The filter goes, with its subscriptions and rules. The events stay.
          </ConfirmAction>
          <Select
            label="Look for"
            multiple
            options={[
              { value: 'person', label: 'Person' },
              { value: 'vehicle', label: 'Vehicle' },
              { value: 'animal', label: 'Animal' },
            ]}
            values={wake}
            onToggle={(value, on) => {
              setWake((was) => (on ? [...was, value] : was.filter((one) => one !== value)));
            }}
          />
          <Slider
            label="Confidence"
            value={slider}
            onChange={setSlider}
            formatValue={(v) => `${String(v)} %`}
          />
        </div>
      </div>
      <DoDont
        good={{
          example: (
            <Select
              label="Follow automatically"
              value="everything"
              onChange={() => undefined}
              options={[
                { value: '', label: 'Off', group: 'mode' },
                { value: 'everything', label: 'Everything', group: 'mode' },
                { value: 'dune', label: 'Dune people', group: 'filters' },
                { value: 'gate', label: 'Gate cars', group: 'filters' },
              ]}
            />
          ),
          why: 'built-in choices, then the owner’s own: two groups with no label, the hairline between them the only divider; the keys walk the list as one.',
        }}
        bad={{
          example: (
            <Select
              label="Follow automatically"
              value="everything"
              onChange={() => undefined}
              options={[
                { value: '', label: 'Off' },
                { value: 'everything', label: 'Everything' },
                { value: 'divider', label: '──────────', disabled: true },
                { value: 'dune', label: 'Dune people' },
                { value: 'gate', label: 'Gate cars' },
              ]}
            />
          ),
          why: 'a disabled “──────” option as the divider: it is an option the keys stop on and a screen reader reads out.',
        }}
      />
      <Sub>Choices</Sub>
      <div className={styles.panel}>
        <div className={styles.row}>
          <Checkbox
            label="Person"
            checked={checked}
            onChange={(event) => {
              setChecked(event.target.checked);
            }}
          />
          <Checkbox label="Mixed" indeterminate checked={false} onChange={() => undefined} />
          <Checkbox label="Disabled" disabled checked={false} onChange={() => undefined} />
          <Switch label="Seamless tiles" checked={on} onChange={setOn} />
          <Switch label="Dim while catching up" checked={off} onChange={setOff} />
          <RadioGroup
            label="Keep"
            options={[
              { value: 'days', label: 'For a number of days' },
              { value: 'forever', label: 'Indefinitely' },
            ]}
            value={radio}
            onChange={setRadio}
          />
        </div>
      </div>
      <Sub>Marks and states</Sub>
      <div className={styles.panel}>
        <div className={styles.row}>
          <Badge>Labs</Badge>
          <Badge variant="subtle">New</Badge>
          <Badge tone="warning">Needs models</Badge>
          <Badge tone="warning">No worker can run this</Badge>
          <Badge tone="danger">Failed</Badge>
          <Chip label="Ada" avatar onRemove={() => undefined} />
          <Avatar name="Ada Lovelace" size="sm" />
          <Avatar name="Ada Lovelace" />
          <StatusDot tone="success" label="Online" />
          <StatusDot tone="info" label="Connecting" />
          <StatusDot tone="warning" label="Needs attention" />
          <StatusDot tone="danger" label="Offline" />
          <StatusDot tone="neutral" label="Not checked" />
          <StatusText tone="success">Online</StatusText>
          <StatusText tone="danger">Unreachable</StatusText>
          <Severity level={3} />
          <InfoTip about="Pre-roll">Footage kept from before an event starts.</InfoTip>
        </div>
      </div>
      <Sub>InfoTip area</Sub>
      <InfoTipAreaSpecimen />
      <Sub>Skeleton</Sub>
      <div className={styles.panel}>
        <SkeletonGroup label="Events">
          <div className={styles.stack} style={{ gap: 'var(--space-2)' }}>
            <Skeleton shape="line" width="40%" />
            <Skeleton shape="line" width="70%" />
            <div className={styles.row}>
              <Skeleton shape="block" width={160} height={90} />
              <Skeleton shape="block" width={160} height={90} />
              <Skeleton shape="round" width={32} height={18} />
            </div>
          </div>
        </SkeletonGroup>
      </div>
      <Sub>A settings card being read</Sub>
      <DoDont
        good={{
          example: (
            <SettingGroup title="Main stream">
              <SettingRowsSkeleton label="Main stream" rows={3} notes={1} />
            </SettingGroup>
          ),
          why: 'The first read of what a camera holds: the card with its title, and a label and a value for each row to come (SettingRowsSkeleton).',
        }}
        bad={{
          example: (
            <>
              <Button variant="link" busy>
                Refresh
              </Button>
              <SettingGroup title="Main stream">{null}</SettingGroup>
            </>
          ),
          why: 'An empty card under a link that turns: nobody pressed it, and nothing says what is about to come.',
        }}
      />
      <Sub>Picture busy</Sub>
      <DoDont
        good={{
          example: (
            <span className={styles.doDontSpecimen}>
              <span className={styles.doDontSpecimenRow}>
                <PictureBusySpecimen />
                <Button variant="primary" icon aria-label="Pause" title="Pause (Space)">
                  <Icon icon={Pause} />
                </Button>
              </span>
            </span>
          ),
          why: 'A player waiting on Bullseye: the last frame stays, and past --motion-busy-delay the shared spinner shows over it (usePictureBusy, the picture aria-busy). Pause and Play still answer.',
        }}
        bad={{
          example: (
            <span className={styles.doDontSpecimen}>
              <span className={styles.doDontSpecimenRow}>
                <span className={styles.doDontPicture} />
                <Button variant="primary" icon busy aria-label="Pause" title="Pause (Space)">
                  <Icon icon={Pause} />
                </Button>
              </span>
            </span>
          ),
          why: 'The busy spinner on a playback toggle: a busy button drops its clicks, so the viewer cannot pause or play until Bullseye answers.',
        }}
      />
    </Block>
  );
}

function Molecules() {
  const [quality, setQuality] = useState('auto');
  const [range, setRange] = useState('1d');
  const [tab, setTab] = useState('timeline');
  const [feedChoice, setFeedChoice] = useState<FeedChoice>('alerts');
  return (
    <Block
      id="molecules"
      title="Molecules"
      rule="Atoms combined for one job. Two to four short choices are a segmented control; more is a Select."
    >
      <div className={styles.stack}>
        <div className={styles.panel}>
          <div className={styles.stack}>
            <SegmentedControl
              label="Live quality"
              fill
              options={[
                { value: 'auto', label: 'Auto' },
                { value: 'high', label: 'High' },
                { value: 'low', label: 'Low' },
              ]}
              value={quality}
              onChange={setQuality}
            />
            <SegmentedControl
              label="Range"
              options={[
                { value: '1d', label: '1D' },
                { value: '1w', label: '1W' },
                { value: '1m', label: '1M' },
              ]}
              value={range}
              onChange={setRange}
            />
            <Tabs
              label="Panel"
              idBase="ds-tabs"
              tabs={[
                { value: 'timeline', label: 'Timeline' },
                { value: 'feed', label: 'Feed' },
              ]}
              value={tab}
              onChange={setTab}
            />
            {/* The Feed's picker: All | Detections and a menu of the saved filters, on a phone and in a panel alike. */}
            <FeedPicker choice={feedChoice} onChoose={setFeedChoice} lists={DS_LISTS} />
            <ActionLinks>
              <Button variant="link">Create new</Button>
              <Button variant="link">Manage</Button>
            </ActionLinks>
          </div>
        </div>
        {/* One look: capsule tabs over segments, the phone's Events page. */}
        <DoDont
          good={{
            example: (
              <div className={styles.tabsOverSegments}>
                <Tabs
                  label="Events page"
                  idBase="ds-tabs-good"
                  tabs={[
                    { value: 'events', label: 'Events' },
                    { value: 'notices', label: 'Notifications' },
                  ]}
                  value="events"
                  onChange={() => undefined}
                />
                <FeedPicker choice="detections" onChoose={() => undefined} lists={DS_LISTS} />
              </div>
            ),
            why: 'capsule tabs and segments are one look: the same track, the same raised pill, its words in the primary text colour.',
          }}
          bad={{
            example: (
              <div className={`${styles.tabsOverSegments} ${styles.tabsInAccent}`}>
                <Tabs
                  label="Events page, old"
                  idBase="ds-tabs-bad"
                  tabs={[
                    { value: 'events', label: 'Events' },
                    { value: 'notices', label: 'Notifications' },
                  ]}
                  value="events"
                  onChange={() => undefined}
                />
                <FeedPicker choice="detections" onChoose={() => undefined} lists={DS_LISTS} />
              </div>
            ),
            why: 'the chosen tab in the accent over neutral segments: two looks one over the other.',
          }}
        />
        {/* A filled track in the docked feed: each choice starts from its own width. */}
        <DoDont
          good={{
            example: (
              <div className={styles.dockedFeedWidth}>
                <FeedPicker choice="detections" onChoose={() => undefined} lists={DS_LISTS} />
              </div>
            ),
            why: 'filling its line, each choice starts from its own width and the room left is shared: Detections keeps its padding beside a short All.',
          }}
          bad={{
            example: (
              <div className={`${styles.dockedFeedWidth} ${styles.evenSplit}`}>
                <FeedPicker choice="detections" onChoose={() => undefined} lists={DS_LISTS} />
              </div>
            ),
            why: 'an even split with no padding: All gets room it does not need and Detections presses its words against its pill.',
          }}
        />
        {/* README rule 25: a text link ends with its words. */}
        <DoDont
          good={{
            example: <Button variant="link">Module settings</Button>,
            why: 'a text link ends with its words, which say where it goes.',
          }}
          bad={{
            example: <Button variant="link">Module settings ›</Button>,
            why: 'a "›" or ">" after a link\'s words.',
          }}
        />
        {/* README rule 27: the keycap's character first, the key's place only for a non-Latin layout. */}
        <DoDont
          good={{
            example: <code>shortcutKey(event) === &apos;,&apos;</code>,
            why: 'the keycap\'s character, its place only for a non-Latin layout: the French "," and the Russian "б" both step a frame.',
          }}
          bad={{
            example: <code>event.code === &apos;Comma&apos;</code>,
            why: 'the place alone: on French AZERTY the "," key does nothing and the ";" key steps a frame.',
          }}
        />
        <Callout tone="info">Recording starts once the camera answers.</Callout>
        <Callout tone="warning">This camera&rsquo;s clock is 12 s off.</Callout>
        <Callout tone="danger" action={<Button variant="link">Replace login</Button>}>
          The login of this camera cannot be opened.
        </Callout>
        {/* patterns/events.md, The results: a failed search in Bullseye's words, one way on (2026-12-06). */}
        <DoDont
          good={{
            example: (
              <Callout tone="danger" action={<Button variant="link">Clear the plate</Button>}>
                This plate cannot be searched. Use up to 32 letters or digits; ? is one character
                and * any run.
              </Callout>
            ),
            why: 'what Bullseye refused, in its words, and the one way on; a search that failed for anything else says "Bullseye could not run this search." with Try again.',
          }}
          bad={{
            example: (
              <p className={styles.dontRedLine}>
                Search failed. The request cannot be used as it is.
              </p>
            ),
            why: 'the server’s own title as the reason, in red, saying nothing of what to change; or the whole search refused because one person in its address was deleted.',
          }}
        />
        {/* patterns/events.md, The results: a module the box says is off is named, never blamed on the field (2026-12-07). */}
        <DoDont
          good={{
            example: (
              <Callout
                tone="danger"
                action={
                  <ActionLinks divided={false}>
                    <a href="#/settings/intelligence/plates">Switch Licence plates on</a>
                  </ActionLinks>
                }
              >
                Licence plates is off, so Bullseye cannot search by it.
              </Callout>
            ),
            why: 'the module that is off, by its name, and the way to its tab.',
          }}
          bad={{
            example: (
              <Callout tone="danger" action={<Button variant="link">Clear the plate</Button>}>
                This plate cannot be searched. Use up to 32 letters or digits; ? is one character
                and * any run.
              </Callout>
            ),
            why: 'the plate blamed while the module is off: nothing typed was wrong, and clearing it hides the reason.',
          }}
        />
        <div className={styles.panel}>
          <UsageBar
            label="Storage"
            segments={[
              {
                key: 'rec',
                label: 'Recordings',
                value: 1.2,
                color: 'var(--color-usage-recordings)',
              },
              { key: 'other', label: 'Other data', value: 0.4, color: 'var(--color-usage-other)' },
              { key: 'free', label: 'Free', value: 2, color: 'var(--color-usage-free)' },
            ]}
            notes={[{ key: 'cases-only', label: 'Cases only', value: 0.1 }]}
            format={(v) => `${v.toFixed(1)} TB`}
          />
        </div>
        <div className={styles.panel}>
          <UsageBar
            label="Storage by quality, with event footage"
            segments={[
              {
                key: 'high',
                label: 'High quality',
                value: 0.9,
                color: 'var(--color-quality-high)',
              },
              {
                key: 'high-events',
                label: 'High quality events',
                value: 0.2,
                color: 'var(--color-quality-high-event)',
                events: 'high',
              },
              { key: 'low', label: 'Low quality', value: 0.3, color: 'var(--color-quality-low)' },
              {
                key: 'low-events',
                label: 'Low quality events',
                value: 0.1,
                color: 'var(--color-quality-low-event)',
                events: 'low',
              },
              { key: 'free', label: 'Free', value: 2, color: 'var(--color-usage-free)' },
            ]}
            format={(v) => `${v.toFixed(1)} TB`}
          />
        </div>
        <div className={styles.panel}>
          <UsageBar
            label="Storage by camera, with event footage"
            segments={[
              {
                key: 'dune',
                label: 'Dune',
                value: 1.15,
                color: 'var(--color-camera-1)',
                parts: [
                  { key: 'regular', value: 1.03 },
                  { key: 'events-high', value: 0.08, events: 'high' },
                  { key: 'events-low', value: 0.04, events: 'low' },
                ],
              },
              { key: 'yard', label: 'Yard', value: 0.5, color: 'var(--color-camera-2)' },
              { key: 'free', label: 'Free', value: 2, color: 'var(--color-usage-free)' },
            ]}
            format={(v) => `${v.toFixed(1)} TB`}
            popover={
              <CameraHoverTable
                rows={HOVER_SAMPLE}
                limit={3}
                events
                format={(v) => `${v.toFixed(1)} TB`}
              />
            }
          />
        </div>
        {/* foundations.md, Named cameras never share a colour (2026-12-08). */}
        <DoDont
          good={{
            example: (
              <UsageBar
                label="Storage by camera, distinct colours"
                segments={[
                  { key: 'a', label: 'Gate', value: 1.15, color: 'var(--color-camera-1)' },
                  { key: 'b', label: 'Yard', value: 0.5, color: 'var(--color-camera-2)' },
                  { key: 'free', label: 'Free', value: 2, color: 'var(--color-usage-free)' },
                ]}
                format={(v) => `${v.toFixed(1)} TB`}
              />
            ),
            why: 'each named camera has its own colour: its place among the named cameras sorted by id.',
          }}
          bad={{
            example: (
              <UsageBar
                label="Storage by camera, one colour twice"
                segments={[
                  { key: 'a', label: 'Gate', value: 1.15, color: 'var(--color-camera-1)' },
                  { key: 'b', label: 'Yard', value: 0.5, color: 'var(--color-camera-1)' },
                  { key: 'free', label: 'Free', value: 2, color: 'var(--color-usage-free)' },
                ]}
                format={(v) => `${v.toFixed(1)} TB`}
              />
            ),
            why: 'two named cameras in one colour: a colour by place among all cameras repeats past eight.',
          }}
        />
        <Collapsible title="Storage per camera (closed by default, remembered)">
          <p className={styles.empty}>
            A sortable table of every camera, as on the Retention settings page.
          </p>
        </Collapsible>
        {/* patterns/settings.md, Storage per camera: a deleted camera's Delete footage (2026-11-23). */}
        <DeletedFootageSpecimen />
        {/* patterns/devices.md, Remove camera asks about its footage (2026-11-23). */}
        <RemoveCameraFootageSpecimen />
        <Collapsible title="Advanced">
          <p className={styles.empty}>Rows that most people never change.</p>
        </Collapsible>
        {/* FactList and FactRow: rows that only say, an icon in its tone, the name, the value. */}
        <FactList label="Fact rows">
          <FactRow icon={Check} tone="success" mark="Matched" label="Camera" value="Dune" />
          <FactRow icon={X} tone="danger" mark="Not matched" label="Car" value="" />
          <FactRow
            icon={Clock}
            tone="muted"
            mark="Counted at the time"
            label="Moving"
            value="Counted at the time"
          />
          <FactRow icon={Bell} tone="neutral" mark="Notice" label="Push to you" value="Sent" />
        </FactList>
        <FactList
          label="Fact rows, a note"
          note="The filter has no conditions: every event is in it."
        />
      </div>
      <h3 className={styles.sub}>A chip&rsquo;s remove button under a finger</h3>
      <DoDont
        good={{
          example: (
            <div className={styles.row}>
              {['Gate', 'Front garden'].map((name) => (
                <span key={name} className={styles.chipTouch}>
                  <Chip label={name} onRemove={() => undefined} />
                </span>
              ))}
            </div>
          ),
          why: 'on touch the chip itself is higher and holds its ×’s target (dashed here), from the end of the words to its own end; the chips stand as near each other as with a mouse.',
        }}
        bad={{
          example: (
            <div>
              <div className={styles.row}>
                {['Gate', 'Front garden'].map((name) => (
                  <span key={name} className={styles.chipStretched}>
                    <Chip label={name} onRemove={() => undefined} />
                  </span>
                ))}
              </div>
              <div className={styles.row}>
                {['Gate', 'Yard'].map((name) => (
                  <span key={name} className={styles.chipScattered}>
                    <Chip label={name} onRemove={() => undefined} />
                  </span>
                ))}
              </div>
            </div>
          ),
          why: 'a screen that stretches the chip’s button from outside: the × hangs over the edge. Nor the target’s room left empty around small chips: they look scattered.',
        }}
      />
      <h3 className={styles.sub}>A refused chip field</h3>
      <DoDont
        good={{
          example: (
            <ChipInput
              label="Plates"
              values={[]}
              onChange={() => undefined}
              error="Enter a plate."
            />
          ),
          why: "ChipInput's own error: the field marked and the words under it, as TextInput says one.",
        }}
        bad={{
          example: (
            <div>
              <ChipInput label="Plates" values={[]} onChange={() => undefined} invalid />
              <p className={styles.caption}>Enter a plate.</p>
            </div>
          ),
          why: 'a line the screen draws beside the field, in its own look and not tied to it (fix the shared component, never the screen).',
        }}
      />
    </Block>
  );
}

interface Camera {
  name: string;
  status: 'Online' | 'Offline';
  model: string;
}

const CAMERAS: readonly Camera[] = [
  { name: 'Dune', status: 'Online', model: 'Bullet 4K' },
  { name: 'Gantry', status: 'Online', model: 'Dome 2K' },
  { name: 'Workshop', status: 'Offline', model: 'Dome 2K' },
];

/* The time charts' sample: an hour by the minute, fixed so the page builds the same each time. */
const CHART_START = Date.UTC(2026, 10, 1, 9, 0);
const CHART_STEP = 60_000;

/** A smooth made-up series around a level, with a gap of not-measured minutes in the middle. */
/** A series the box does not report yet: its legend says so. */
const NOT_MEASURED_YET: readonly null[] = Array.from({ length: 61 }, () => null);

function wave(seed: number, level: number, swing: number): (number | null)[] {
  return Array.from({ length: 61 }, (_, i) =>
    i >= 28 && i < 31
      ? null
      : Math.max(0, level + swing * Math.sin(i / 6 + seed) * Math.cos(i / 17 + seed * 2)),
  );
}

/** A pressure strip's sample: an hour by the minute, calm, a gap not measured, then busier to 34 %. */
const PRESSURE: readonly (number | null)[] = Array.from({ length: 61 }, (_, i) => {
  if (i >= 18 && i < 24) return null;
  if (i >= 50) return 14 + 2 * (i - 50);
  return 2 + 4 * Math.abs(Math.sin(i / 5));
});

/** A flow path's sample: the detection stream of one camera, losing frames while the detector is busy. */
const FLOW: readonly FlowStage[] = [
  { label: 'Camera', value: '5 fps', detail: 'sub stream, 1.2 Mb/s', rate: 5, state: 'ok' },
  { label: 'Received', value: '5 fps', detail: 'none lost', rate: 5, state: 'ok' },
  {
    label: 'Decoded',
    value: '5 fps',
    detail: 'hardware, 6 ms a frame',
    rate: 5,
    state: 'warning',
    lost: { rate: 0.9, label: '0.9 fps skipped while busy' },
  },
  { label: 'Analysed', value: '4.1 fps', detail: 'of 5 asked', rate: 4.1, state: 'none' },
];

function Organisms() {
  const [selected, setSelected] = useState<string | null>('Gantry');
  return (
    <Block
      id="organisms"
      title="Organisms"
      rule="Whole blocks of a screen. Never a hand-made table or card."
    >
      <div className={styles.stack}>
        <div className={styles.grid}>
          <Card title="Cameras" icon={Camera}>
            <span className={styles.caption}>A titled block on a dashboard.</span>
          </Card>
          <Card
            title="Storage"
            icon={HardDrive}
            status={<StatusDot tone="success" label="Healthy" />}
          >
            <span className={styles.caption}>With a state after its title.</span>
          </Card>
        </div>
        <div className={styles.panel}>
          <Table
            label="Cameras"
            columns={[
              {
                key: 'dot',
                header: 'Status',
                hideHeader: true,
                kind: 'dot',
                render: (row: Camera) => (
                  <StatusDot
                    tone={row.status === 'Online' ? 'success' : 'danger'}
                    label={row.status}
                  />
                ),
              },
              { key: 'name', header: 'Name', render: (row: Camera) => row.name },
              {
                key: 'status',
                header: 'Status',
                render: (row: Camera) => (
                  <StatusText tone={row.status === 'Online' ? 'success' : 'danger'}>
                    {row.status}
                  </StatusText>
                ),
              },
              { key: 'model', header: 'Model', render: (row: Camera) => row.model },
            ]}
            rows={CAMERAS}
            rowKey={(row) => row.name}
            selection={{ columnKey: 'name', selectedKey: selected, onSelect: setSelected }}
          />
        </div>
        <div className={styles.panel}>
          <ExpandableTable />
        </div>
        <div className={styles.panel}>
          <SizeTable />
        </div>
        {/* patterns/devices.md, The screen: the cameras on a phone, one dense row each (2026-11-28). */}
        <DevicePhoneRowsSpecimen />
        <ChartCrosshair>
          <div className={styles.grid}>
            <Card title="CPU">
              <TimeChart
                label="CPU"
                startMs={CHART_START}
                stepMs={CHART_STEP}
                areas={[
                  { key: 'rec', label: 'Recording', color: 1, values: wave(0, 18, 6) },
                  { key: 'det', label: 'Detection', color: 2, values: wave(1, 34, 12) },
                ]}
                stacked
                line={{ key: 'load', label: 'Load average', color: 5, values: wave(2, 2.4, 1) }}
                leftUnit="%"
              />
            </Card>
            <Card title="Network">
              <TimeChart
                label="Network"
                startMs={CHART_START}
                stepMs={CHART_STEP}
                areas={[
                  { key: 'in', label: 'In from cameras', color: 1, values: wave(3, 70, 8) },
                  { key: 'out', label: 'Out to viewers', color: 2, values: wave(4, 12, 9) },
                ]}
                line={{
                  key: 'packets',
                  label: 'Packets/s',
                  color: 5,
                  values: NOT_MEASURED_YET,
                }}
                leftUnit="Mb/s"
              />
            </Card>
          </div>
        </ChartCrosshair>
        <Card title="Pressure">
          <div className={styles.stack}>
            <PressureStrip label="CPU pressure" values={PRESSURE} now={34} />
            <PressureStrip label="Memory pressure" values={[null, null, null]} now={null} />
          </div>
        </Card>
        <Card title="Dune">
          <FlowPath title="Detection path" stages={FLOW} max={5} />
        </Card>
        <StillSpecimen />
        <h3 className={styles.sub}>A state and its reason</h3>
        <DoDont
          good={{
            example: (
              <div className={styles.panel}>
                <KeyValueList
                  items={[
                    {
                      key: 'status',
                      label: 'Status',
                      value: <StatusText tone="warning">Connecting</StatusText>,
                      detail: DS_STATUS_REASON,
                    },
                    { key: 'model', label: 'Model', value: 'Turret HD' },
                  ]}
                />
              </div>
            ),
            why: "The word alone, its reason on the row's muted second line (KeyValueList's detail).",
          }}
          bad={{
            example: (
              <div className={styles.panel}>
                <KeyValueList
                  items={[
                    {
                      key: 'status',
                      label: 'Status',
                      value: (
                        <>
                          <StatusText tone="warning">Connecting</StatusText>: {DS_STATUS_REASON}
                        </>
                      ),
                    },
                    { key: 'model', label: 'Model', value: 'Turret HD' },
                  ]}
                />
              </div>
            ),
            why: 'the word and its reason joined by a colon after the label’s own break: a sub-label and one long right-aligned sentence ("double colon really?").',
          }}
        />
      </div>
    </Block>
  );
}

const DS_STATUS_REASON =
  'This camera was sending video and stopped. Bullseye keeps trying to reconnect.';

/** A moment on a keyframe of the demo stills (every 2 s), so that its picture is of it. */
const STILL_SPECIMEN_MS = Date.UTC(2026, 10, 3, 13, 41, 54);

const stillOf = (atMs: number) => ({
  url: `/api/devices/Gate/footage/still?at=${String(atMs)}`,
  atMs,
});

/**
 * `StillImage`: every picture shows its time in one chip at its bottom right (an event's picture
 * the event's time, with no mark); only a screen with the time written under it leaves it out.
 */
function StillSpecimen() {
  const loader = useMemo(() => new StillLoader({ fetch: mockStillFetch }), []);
  const time = formatClock(STILL_SPECIMEN_MS, { seconds: true });
  return (
    <StillLoaderContext value={loader}>
      <div className={styles.grid}>
        <div className={styles.stack}>
          <StillImage cameraName="Gate" time={time} still={stillOf(STILL_SPECIMEN_MS)} />
          <span className={styles.caption}>Its time, on every picture.</span>
        </div>
        <div className={styles.stack}>
          <StillImage
            cameraName="Gate"
            time={time}
            still={{ ...stillOf(STILL_SPECIMEN_MS + 1_900), eventMs: STILL_SPECIMEN_MS }}
          />
          <span className={styles.caption}>
            An event&apos;s picture: the event&apos;s time, no mark; another moment is said in its
            title.
          </span>
        </div>
        <div className={styles.stack}>
          <StillImage
            cameraName="Gate"
            time={time}
            still={stillOf(STILL_SPECIMEN_MS)}
            timeChip={false}
          />
          <span className={styles.caption}>{time}: written under it, so no chip.</span>
        </div>
        <div className={styles.stack}>
          <StillImage
            className={styles.stillCaller}
            aspect="4 / 1"
            cameraName="Gate"
            time={time}
            still={stillOf(STILL_SPECIMEN_MS)}
            timeChip={false}
          />
          <span className={styles.caption}>
            A caller&apos;s class sets its size (a plate&apos;s crop, 112 px, 4 / 1) and always
            wins, whatever order the sheets load in. Don&apos;t: a longer selector to outrank the
            slot.
          </span>
        </div>
      </div>
    </StillLoaderContext>
  );
}

const EXPANDABLE_COLUMNS: readonly TableColumn<Camera>[] = [
  { key: 'name', header: 'Name', render: (row: Camera) => row.name },
  { key: 'status', header: 'Status', group: 'Now', render: (row: Camera) => row.status },
  { key: 'model', header: 'Model', group: 'Hardware', render: (row: Camera) => row.model },
];

const SIZE_COLUMNS: readonly TableColumn<Camera>[] = [
  { key: 'name', header: 'Camera', render: (row: Camera) => row.name },
  {
    key: 'high',
    header: 'High quality',
    width: 140,
    render: (row: Camera) =>
      row.status === 'Online' ? (
        <CellStack value="43.6 GB" detail="3 of 9 d" />
      ) : (
        <CellStack value="52.6 MB" detail="goes first for space" />
      ),
  },
  {
    key: 'low',
    header: 'Low quality',
    width: 140,
    render: () => <CellStack value="8.20 GB" detail="9 of 12 d" />,
  },
];

/** Two facts in a cell (Storage per camera): the size, and under it how long it lasts, smaller and muted. */
function SizeTable() {
  return (
    <Table
      label="Storage per camera"
      columns={SIZE_COLUMNS}
      rows={CAMERAS}
      rowKey={(row) => row.name}
    />
  );
}

/** A table whose rows open onto a details row (the System page's camera flow paths). */
function ExpandableTable() {
  const [open, setOpen] = useState<string | null>('Gantry');
  return (
    <Table
      label="Cameras with details"
      columns={EXPANDABLE_COLUMNS}
      rows={CAMERAS}
      rowKey={(row) => row.name}
      expansion={{
        openKey: open,
        onToggle: (key) => {
          setOpen((current) => (current === key ? null : key));
        },
        render: (row) => (
          <span className={styles.caption}>
            {row.name}: {row.status}, {row.model}.
          </span>
        ),
      }}
    />
  );
}

/** A screen whose code could not be fetched; asked, the page's server names no newer build. */
function CodeGoneSpecimen(): never {
  throw new TypeError('Failed to fetch dynamically imported module: design-system specimen');
}

function SectionTabsPattern() {
  return (
    <Block
      id="section-tabs"
      title="Section tabs at phone width scroll in their track"
      rule="A settings section of several parts has capsule Tabs under its title, an address per tab (Storage & Retention; Settings › Intelligence: Detection, Background analysis, Models, then a tab per module, module settings tabs 2026-11-23; patterns/settings.md, Section tabs at phone width scroll in their track). At 360, 390 and 430 px the bar scrolls sideways inside its own track; the chosen tab is scrolled into view when the page opens and when it changes; labels never shrink, wrap or cut, and the page never scrolls sideways. Don't: a Select standing in for the tabs, or labels cut to fit."
    >
      <SectionTabsSpecimen />
    </Block>
  );
}

function SettingsTablePattern() {
  const [own, setOwn] = useState<Readonly<Record<string, boolean>>>({ Gantry: true });
  // What is saved; `own` is the table's draft until the page's Save bar writes it.
  const saved: Readonly<Record<string, boolean>> = { Gantry: true };
  const staged = CAMERAS.filter((row) => own[row.name] !== saved[row.name]).length;
  const inherited = false;
  return (
    <Block
      id="settings-table"
      title="Settings in a table"
      rule="A dense table may hold one setting per cell (the Intelligence page's cameras): the accent mark for a camera's own value, the control, and the reset to the global value after it, as a settings row has them. A cell never saves on its own: its change, and its reset, join the screen's Save bar like every other setting. A column's explanation is an (i) after its header."
    >
      <div className={styles.panel}>
        <Table
          label="Cameras and their detection"
          columns={[
            { key: 'name', header: 'Camera', render: (row: Camera) => row.name },
            {
              key: 'detection',
              header: 'Detection',
              info: 'Each camera follows the global setting until it has its own value.',
              render: (row: Camera) => {
                const value = own[row.name];
                const id = `ds-detection-${row.name}`;
                return (
                  <SettingCell
                    describedBy={id}
                    shown={
                      value === undefined
                        ? { marked: false, description: 'Follows the global setting: off.' }
                        : {
                            marked: true,
                            description: 'Set for this camera.',
                            reset: {
                              text: 'Use the global value: off',
                              name: `Use the global value for Detection on ${row.name}: off`,
                              onReset: () => {
                                setOwn(
                                  Object.fromEntries(
                                    Object.entries(own).filter(([name]) => name !== row.name),
                                  ),
                                );
                              },
                            },
                          }
                    }
                  >
                    <Switch
                      label={`Detection on ${row.name}`}
                      hideLabel
                      checked={value ?? inherited}
                      describedBy={id}
                      onChange={(next) => {
                        setOwn({ ...own, [row.name]: next });
                      }}
                    />
                  </SettingCell>
                );
              },
            },
            { key: 'model', header: 'Model', render: (row: Camera) => row.model },
          ]}
          rows={CAMERAS}
          rowKey={(row) => row.name}
        />
        <span className={styles.caption}>
          {staged === 0
            ? 'Nothing unsaved.'
            : `${String(staged)} unsaved ${staged === 1 ? 'change' : 'changes'}: the page's Save bar writes them.`}
        </span>
      </div>
    </Block>
  );
}

/** The Event types table: one header row, Type and Detect, for every group. */
function EventTypesPattern() {
  const [detect, setDetect] = useState<ReadonlySet<string>>(
    new Set(['cam', 'cam.motion', 'cam.tamper', 'ours', 'ours.person']),
  );
  return (
    <Block
      id="event-types"
      title="Event types table"
      rule="One header row of words only: Type and Detect, aligned for every group; its help in the title's (i); the box column one target wide at the right, the name taking the rest (two lines at most, wrapping between words), the fold chevron before it and its (i) after it. Each group's (i) says where its events come from. Under the table one quiet line links to the filters on the Events page: alerts and kept footage are filters, never columns here."
    >
      <SettingGroup
        title="Event types"
        info={
          <>
            <p>Detect: makes an event of this type.</p>
            <p>Alerts and kept footage: the filters on the Events page, such as Camera alarms.</p>
          </>
        }
      >
        <CheckboxTree
          label="Event types"
          tickParents
          mixedTicksAll
          nameHeading="Type"
          heading={{ label: 'Detect' }}
          checked={detect}
          onChange={setDetect}
          items={[
            {
              id: 'cam',
              label: 'Camera alarms',
              title: 'Camera alarms',
              after: (
                <InfoTip about="Camera alarms">
                  Sent by the camera over ONVIF (Profile T alarms, or Profile S events).
                </InfoTip>
              ),
              fold: 'open',
              children: [
                { id: 'cam.motion', label: 'Motion' },
                { id: 'cam.tamper', label: 'Tamper' },
              ],
            },
            {
              id: 'ours',
              label: 'Bullseye detections',
              title: 'Bullseye detections',
              after: (
                <InfoTip about="Bullseye detections">Found by Bullseye on the server.</InfoTip>
              ),
              fold: 'open',
              children: [
                {
                  id: 'ours.person',
                  label: 'Person',
                  ariaLabel: 'Detect Person, Bullseye detections',
                },
              ],
            },
          ]}
        />
        <p className={styles.caption}>
          Alerts and kept footage: <a href="#filters-do-dont">the filters on the Events page</a>
        </p>
      </SettingGroup>
    </Block>
  );
}

const DS_STATUS = [
  { value: 'online', label: 'Online', count: 8 },
  { value: 'unreachable', label: 'Unreachable', count: 1 },
  { value: 'connecting', label: 'Connecting', count: 0 },
];

const DS_PLACES_CAMERAS = [
  { id: 'gate', name: 'Gate' },
  { id: 'yard', name: 'Yard' },
  { id: 'barn', name: 'Barn' },
];
const dsZone = (id: string, name: string): Zone => ({
  id,
  name,
  kind: 'zone',
  points: [],
  labels: [],
  minBoxHeight: null,
  color: 'zone-1',
});
const DS_PLACES_ZONES = new Map([['gate', [dsZone('drive', 'Dune'), dsZone('path', 'Path')]]]);

/** One look for every list of ticks: the shared tree, never a hand-made list. */
function CheckboxListsPattern() {
  const [status, setStatus] = useState<ReadonlySet<string>>(new Set(['online']));
  const [places, setPlaces] = useState<Places>({
    whole: ['yard'],
    zoned: { gate: ['drive', 'path'] },
    moving: false,
  });
  return (
    <Block
      id="checkbox-lists"
      title="Lists of ticks"
      rule="Every list of checkboxes is one CheckboxTree, compact rows (the dense list-row token): the Events search column (groups that fold, a mixed parent), a filter column's sections (a count at the right, no parent where a section has no all), the filter editor's cameras (a ticked camera's small choice at its row's end, opening the zone choice under it). A row that cannot change here is an item's disabled, shown as it is, its title saying why on hover; never hidden or greyed out without a reason. A screen never draws a list of Checkbox in a map: a guard test fails on one."
    >
      <DoDont
        good={{
          example: (
            <div className={styles.feedDemo}>
              <CheckboxTree
                label="Status"
                items={DS_STATUS.map((one) => ({
                  id: one.value,
                  label: one.label,
                  count: one.count,
                }))}
                checked={status}
                onChange={setStatus}
              />
              <CameraPlaces
                cameras={DS_PLACES_CAMERAS}
                zones={DS_PLACES_ZONES}
                value={places}
                onChange={setPlaces}
                admin
              />
            </div>
          ),
          why: 'one CheckboxTree: counts in their own column at the right, a row’s own choice at its end.',
        }}
        bad={{
          example: (
            <div className={styles.feedDemo}>
              {DS_STATUS.map((one) => (
                <Checkbox
                  key={one.value}
                  label={`${one.label} (${String(one.count)})`}
                  checked={status.has(one.value)}
                  onChange={() => undefined}
                />
              ))}
            </div>
          ),
          why: 'a screen’s own list of Checkbox in a map (the old Devices filter): another look, its own spacing and counts. "make it all one look".',
        }}
      />
      <DoDont
        good={{
          example: (
            <ul className={styles.menuDemo} aria-label="Gate: where, open">
              <li className={styles.menuDemoRow}>Whole picture</li>
              <li className={styles.menuDemoRow}>
                Dune
                <Icon icon={Check} size="sm" />
              </li>
              <li className={styles.menuDemoRow}>Path</li>
            </ul>
          ),
          why: 'a select’s open list at a tree row’s end: as wide as its longest option, each on one line, the check at its end (Select’s own rows, whatever list is around it).',
        }}
        bad={{
          example: (
            <ul
              className={`${styles.menuDemo} ${styles.menuDemoSqueezed}`}
              aria-label="Gate: where, squeezed"
            >
              <li className={styles.menuDemoRow}>Whole picture</li>
              <li className={styles.menuDemoRow}>
                Dune
                <Icon icon={Check} size="sm" />
              </li>
              <li className={styles.menuDemoRow}>Path</li>
            </ul>
          ),
          why: 'the list as narrow as the quiet select, its words centred, the check on a line of its own between the zones: the tree’s row rule reaching into the list.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.feedDemo}>
              <CheckboxTree
                label="Channels"
                items={[
                  {
                    id: 'push',
                    label: 'Push',
                    disabled: true,
                    title: 'Critical notices keep at least one channel.',
                  },
                  { id: 'email', label: 'E-mail' },
                ]}
                checked={new Set(['push'])}
                onChange={() => undefined}
              />
            </div>
          ),
          why: 'a locked row (an item’s disabled) stays in the list, ticked as it is, and its title says why on hover: "Critical notices keep at least one channel."',
        }}
        bad={{
          example: (
            <div className={styles.feedDemo}>
              <CheckboxTree
                label="Channels, locked without a reason"
                items={[
                  { id: 'push', label: 'Push', disabled: true },
                  { id: 'email', label: 'E-mail' },
                ]}
                checked={new Set(['push'])}
                onChange={() => undefined}
              />
            </div>
          ),
          why: 'a row greyed out (or hidden) with nothing on hover: the user cannot tell why it does not change.',
        }}
      />
    </Block>
  );
}

/** A model of the specimens: what a row of the library shows. */
interface DsModel {
  name: string;
  /** Its version: the wide form's muted second line (with its output format), the narrow form's details. */
  line: string;
  use: 'in_use' | 'fallback' | 'when_needed' | null;
  state: string;
  size: string;
  action: ReactNode;
  /** Under its state: the AI host's word on it, as Not loaded. */
  note?: ReactNode;
}

function dsUseBadge(use: DsModel['use']) {
  switch (use) {
    case 'in_use':
      return <Badge tone="accent">In use</Badge>;
    case 'fallback':
      return (
        <Badge variant="subtle" tone="neutral">
          Not in use
        </Badge>
      );
    case 'when_needed':
      return <Badge variant="subtle">Used when needed</Badge>;
    default:
      return null;
  }
}

/**
 * A Do/Don't half is narrower than the library's five columns (672 px), so the specimen is the
 * library's narrow form, as the page beside the settings menu or a phone draws it: one column, each
 * row stacked, never a table that scrolls sideways. The wide form puts the same facts in columns
 * (Model with its version under it, Use, State, Size, the action).
 */
const DS_MODEL_COLUMNS: readonly TableColumn<DsModel>[] = [
  {
    key: 'name',
    header: 'Model',
    render: (model) => (
      <div
        style={{
          display: 'flex',
          flexDirection: 'column',
          gap: 'var(--space-1)',
          paddingBlock: 'var(--space-2)',
          whiteSpace: 'normal',
        }}
      >
        <span style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-2)' }}>
          <span
            style={{
              color: 'var(--color-text-primary)',
              fontWeight: 'var(--font-weight-bold)',
              overflowWrap: 'anywhere',
            }}
          >
            {model.name}
          </span>
          {dsUseBadge(model.use)}
        </span>
        <span
          style={{
            fontSize: 'var(--font-size-sm)',
            lineHeight: 'var(--line-height-sm)',
            color: 'var(--color-text-tertiary-small)',
          }}
        >
          {model.state}, {model.size}
        </span>
        {model.note}
        {model.action !== null && (
          <span style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-2)' }}>
            {model.action}
          </span>
        )}
      </div>
    ),
  },
];

const DS_DETECTORS: readonly DsModel[] = [
  {
    name: 'yolo26n',
    line: '2026-11-02-88690e11',
    use: 'in_use',
    state: 'Built in',
    size: '9.94 MB',
    action: null,
  },
  {
    name: 'dfine-n',
    line: '2026-10-25-4a2d460e',
    use: null,
    state: 'Not installed',
    size: '15.5 MB',
    action: <Button>Upload the file to install</Button>,
  },
];

const DS_PLATE_MODELS: readonly DsModel[] = [
  {
    name: 'oim-v9t-384',
    line: '1',
    use: null,
    state: 'Installing',
    size: '7.77 MB',
    action: (
      <>
        {/* The row's state says Installing once; the button shows the figure, named in full. */}
        <Button disabled aria-busy aria-label="Installing, 45%">
          45%
        </Button>
        <Button variant="text">Stop</Button>
      </>
    ),
  },
  {
    name: 'easyocr-cyrillic-g2',
    line: '2026-11-16-ec6f003c',
    use: 'when_needed',
    state: 'Installed',
    size: '15.3 MB',
    action: null,
  },
];

/**
 * The model library as the owner asked for it (2026-11-16: a list, like the Cameras page,
 * not cards): a table row per model, grouped by what the models are for, each under its module's own
 * name; a row opens onto what it does, its licence and its speed. `modules` adds a module's group.
 */
/** The camera health card as a camera's tab draws it: the five per-camera rows; `global` adds the two of the whole box. */
function HealthThresholdRows({ layer }: { layer: 'camera' | 'global' }) {
  const rows: readonly (readonly [string, string, string])[] = [
    ['Stream counts as down after', '30', 'sec'],
    ['Stream counts as unstable after', '3', 'drops'],
    ['Unstable stream window', '10', 'min'],
    ['Recording gaps allowed per hour', '2', 'min'],
    ['Same problem if back within', '5', 'min'],
    ...(layer === 'global'
      ? ([
          ['Cameras down together from', '2', 'cameras'],
          ['Cameras down together within', '60', 'sec'],
        ] as const)
      : []),
  ];
  return (
    <SettingGroup title="Camera health">
      {rows.map(([label, value, unit]) => (
        <SettingRow key={label} label={label}>
          <NumberField
            label={label}
            hideLabel
            value={value}
            onChange={() => undefined}
            unit={unit}
          />
        </SettingRow>
      ))}
    </SettingGroup>
  );
}

function ModelRows({ modules = true }: { modules?: boolean }) {
  const [open, setOpen] = useState<string | null>('yolo26n');
  const expansion = {
    openKey: open,
    onToggle: (key: string) => {
      setOpen((was) => (was === key ? null : key));
    },
    render: (model: DsModel) => (
      <KeyValueList
        items={[
          { key: 'does', label: 'What it does', value: 'Finds people, vehicles and animals' },
          { key: 'version', label: 'Version', value: model.line },
          {
            key: 'licence',
            label: 'Licence',
            value: model.name === 'yolo26n' ? 'Ultralytics licence' : 'Apache-2.0',
          },
          { key: 'speed', label: 'Speed on this server', value: '12 ms a frame' },
        ]}
      />
    ),
  };
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-row)' }}>
      <SettingSubheading>Object detection models</SettingSubheading>
      <Table
        label="Object detection models"
        columns={DS_MODEL_COLUMNS}
        rows={DS_DETECTORS}
        rowKey={(model) => model.name}
        expansion={expansion}
      />
      {modules && (
        <>
          <SettingSubheading>Licence plates</SettingSubheading>
          <Table
            label="Licence plates"
            columns={DS_MODEL_COLUMNS}
            rows={DS_PLATE_MODELS}
            rowKey={(model) => model.name}
            expansion={expansion}
          />
        </>
      )}
    </div>
  );
}

/**
 * A detector chosen that the AI host does not run (it refused it, or its file is still on its way):
 * In use stays on the model that runs, and the chosen one says Not loaded under its state. `truthful`
 * false is the Don't the owner met: In use on the chosen model while the old one still ran.
 */
function ChosenModelRows({ truthful }: { truthful: boolean }) {
  const rows: readonly DsModel[] = [
    {
      name: 'yolo26n',
      line: '2026-11-02-88690e11',
      use: truthful ? 'in_use' : 'fallback',
      state: 'Built in',
      size: '9.94 MB',
      action: truthful ? <Button>Use this model</Button> : null,
    },
    {
      name: 'yolo26s',
      line: '2026-11-11-8263eba6',
      use: truthful ? null : 'in_use',
      state: 'Installed',
      size: '38.3 MB',
      action: null,
      note: truthful ? <StatusText tone="warning">Not loaded</StatusText> : undefined,
    },
  ];
  return (
    <Table
      label="Object detection models"
      columns={DS_MODEL_COLUMNS}
      rows={rows}
      rowKey={(model) => model.name}
    />
  );
}

/**
 * The model library until 2026-11-16, now the Don't: one big card per model, as many to a line as
 * fit, the facts and licence filling each (as card rectangles the models took
 * too much space).
 */
function ModelCards() {
  const facts = (size: string, licence: string) => (
    <>
      <KeyValueList items={[{ key: 'size', label: 'Size', value: size }]} />
      <div style={{ display: 'flex', flexDirection: 'column' }}>
        <span style={{ color: 'var(--color-text-secondary)' }}>Licence</span>
        <span>{licence}</span>
      </div>
    </>
  );
  return (
    <div
      style={{
        display: 'grid',
        gridTemplateColumns: 'repeat(auto-fill, minmax(15rem, 1fr))',
        gap: 'var(--space-4)',
      }}
    >
      <Card title="yolo26n" status={<Badge tone="accent">In use</Badge>}>
        <p style={{ margin: 0 }}>Finds people, vehicles and animals</p>
        {facts('9.94 MB', 'Ultralytics licence')}
      </Card>
      <Card
        title="dfine-n"
        status={
          <Badge variant="subtle" tone="neutral">
            Not installed
          </Badge>
        }
      >
        <p style={{ margin: 0 }}>Finds people, vehicles and animals</p>
        {facts('15.5 MB', 'Apache-2.0')}
        <div>
          <Button>Upload the file to install</Button>
        </div>
      </Card>
      <Card title="oim-v9t-384" status={<Badge variant="subtle">Installing</Badge>}>
        <p style={{ margin: 0 }}>Finds licence plates</p>
        {facts('7.77 MB', 'Code MIT; weights licence not stated')}
        <div>
          <Button disabled aria-busy>
            Installing, 45%
          </Button>
        </div>
      </Card>
    </div>
  );
}

/**
 * A module's models (with several models installed, it was unclear how
 * to choose the working one): each says how its module uses it, with the detector's Badge: "In use"
 * in the accent, "Not in use" (neutral: installed, another of its role used) with "Use this model" once per set, "Used when
 * needed" for an optional one with nothing to choose. The Don't is what the owner saw: every one
 * "Installed", and no way to tell or choose which one works. Rows of the library, as every model's.
 */
function ModuleModelRows({ said }: { said: boolean }) {
  const row = (name: string, use: 'in_use' | 'fallback', first = true): DsModel => ({
    name,
    line: '2026-11-16-6233b0d8',
    use: said ? use : null,
    state: 'Installed',
    size: '45.7 MB',
    // The Don't: one "Use this model" on a set's first row only, nothing joining its rows.
    action: said && use === 'fallback' && first ? <Button>Use this model</Button> : null,
  });
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-row)' }}>
      <SettingSubheading>Smart search</SettingSubheading>
      <Table
        label="Smart search"
        columns={DS_MODEL_COLUMNS}
        rows={[
          row('siglip2-b16-224-image', 'in_use'),
          row('siglip2-b16-224-text', 'in_use'),
          row('mobileclip2-s0-image', 'fallback'),
          row('mobileclip2-s0-text', 'fallback', false),
        ]}
        rowKey={(model) => model.name}
      />
    </div>
  );
}

/** A set of a module's models, as the library draws it: one row, its title, its models in the bracket. */
interface DsModelSet {
  title: string;
  use: DsModel['use'];
  state: string;
  size: string;
  models: { name: string; line: string }[];
  action: ReactNode;
}

/** A set's cell: its title, which names the bracket's group, its state and size, its models, its action. */
function DsSetCell({ set }: { set: DsModelSet }) {
  const title = useId();
  return (
    <div
      style={{
        display: 'flex',
        flexDirection: 'column',
        gap: 'var(--space-1)',
        paddingBlock: 'var(--space-2)',
        whiteSpace: 'normal',
      }}
    >
      <span style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-2)' }}>
        <span
          id={title}
          style={{ color: 'var(--color-text-primary)', fontWeight: 'var(--font-weight-bold)' }}
        >
          {set.title}
        </span>
        {dsUseBadge(set.use)}
      </span>
      <span
        style={{
          fontSize: 'var(--font-size-sm)',
          lineHeight: 'var(--line-height-sm)',
          color: 'var(--color-text-tertiary-small)',
        }}
      >
        {set.state}, {set.size}
      </span>
      <BracketGroup titleId={title}>
        {set.models.map((model) => (
          <CellStack key={model.name} value={model.name} detail={model.line} whole />
        ))}
      </BracketGroup>
      {set.action !== null && (
        <span
          style={{
            display: 'flex',
            flexWrap: 'wrap',
            alignItems: 'center',
            gap: 'var(--space-2)',
          }}
        >
          {set.action}
        </span>
      )}
    </div>
  );
}

const DS_SET_COLUMNS: readonly TableColumn<DsModelSet>[] = [
  { key: 'name', header: 'Model', render: (set) => <DsSetCell set={set} /> },
];

/**
 * A module's sets as the library draws them (a pair is one choice): one row per
 * set, its title, its models joined by the bracket (`BracketGroup`), one size and one action; a set
 * missing a model offers to install it, its Use this model disabled with its reason under it.
 */
function ModelSetRows() {
  const towers = (base: string, state: string, version: string) => [
    { name: `${base}-image`, line: `${state}, version ${version}` },
    { name: `${base}-text`, line: `${state}, version ${version}` },
  ];
  const rows: readonly DsModelSet[] = [
    {
      title: 'SigLIP 2 B/16',
      use: 'in_use',
      state: 'Installed',
      size: '904 MB',
      models: towers('siglip2-b16-224', 'Installed', '2026-11-16-6233b0d8'),
      action: null,
    },
    {
      title: 'MobileCLIP2-S0',
      use: null,
      state: 'Partly installed',
      size: '302 MB',
      models: [
        { name: 'mobileclip2-s0-image', line: 'Installed, version 2026-11-16-a3a6810b' },
        { name: 'mobileclip2-s0-text', line: 'Not installed, version 2026-11-16-a3a6810b' },
      ],
      action: (
        <>
          <Button>Install the missing part</Button>
          <Button disabled aria-describedby="ds-set-needs">
            Use this model
          </Button>
          <span
            id="ds-set-needs"
            style={{
              fontSize: 'var(--font-size-sm)',
              lineHeight: 'var(--line-height-sm)',
              color: 'var(--color-text-tertiary-small)',
            }}
          >
            Install mobileclip2-s0-text to use it.
          </span>
        </>
      ),
    },
  ];
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-row)' }}>
      <SettingSubheading>Smart search</SettingSubheading>
      <Table
        label="Smart search"
        columns={DS_SET_COLUMNS}
        rows={rows}
        rowKey={(set) => set.title}
      />
    </div>
  );
}

/** A radio list with a refused choice: its why in its (i), or (the Don't) a note line under the row. */
function ModelChoice({ explained }: { explained: boolean }) {
  const [model, setModel] = useState('yolo11n');
  const reason = 'The file does not match its pinned SHA-256.';
  return (
    <SettingGroup title="Model">
      <SettingRow kind="choice" summary={model} label="Detector model" labelFor="group">
        {() => (
          <RadioGroup
            label="Detector model"
            options={[
              { value: 'yolo11n', label: 'yolo11n (yolo, version 1)' },
              {
                value: 'mock-large',
                label: 'mock-large (yolo, version 0.9), refused',
                disabled: true,
                ...(explained
                  ? {
                      after: (
                        <InfoTip about="mock-large" placement="bottom" align="start">
                          {reason}
                        </InfoTip>
                      ),
                    }
                  : {}),
              },
            ]}
            value={model}
            onChange={setModel}
          />
        )}
      </SettingRow>
      {!explained && <SettingNote>mock-large is refused: {reason}</SettingNote>}
    </SettingGroup>
  );
}

const DS_CLOCK_MODES = [
  { value: 'box', label: 'Sync from the server' },
  { value: 'ntp', label: 'Use NTP server' },
  { value: 'off', label: 'Off' },
];

/** Three radios: stacked by `RadioGroup`, or (the Don't) hand-flowed in a wrapping row. */
function ClockModes({ stacked }: { stacked: boolean }) {
  const [mode, setMode] = useState('box');
  return stacked ? (
    <RadioGroup
      label="Keep cameras on time"
      options={DS_CLOCK_MODES}
      value={mode}
      onChange={setMode}
    />
  ) : (
    <div className={styles.row} role="radiogroup" aria-label="Keep cameras on time">
      {DS_CLOCK_MODES.map((choice) => (
        <Radio
          key={choice.value}
          name="ds-clock-modes-dont"
          label={choice.label}
          checked={mode === choice.value}
          onChange={() => {
            setMode(choice.value);
          }}
        />
      ))}
    </div>
  );
}

function SettingRowKindsPattern() {
  return (
    <Block
      id="setting-row-kinds"
      title="Settings rows by kind"
      rule="Where a setting's control sits is its kind's rule alone, never a measured wrap (patterns/settings.md). Compact (a side panel, and below 1024 px) the label left and one right column, at least 240 px (--size-setting-control) and growing to its control up to 60 % of the row, where every control ends on one right edge; a camera's panel is 560 px (--size-camera-panel), docked only where the page keeps 600 px beside it. A choice that still does not fit becomes a value row. A row under 420 px follows the phone's rules: a switch, a short number and two short segments stay right; segments that are three or more or two over 16 characters, a select, radios, a duration or a switch with a number are a value row, the label then the value with no chevron, the whole row one button that opens the control in a BottomSheet with Done below 1024 px of window and in a Popover by the row from 1024 px, the change kept as the row keeps it, a control that saves at once closing it on success; a slider goes under its label at the full width, its value on the label's line. Tables and lists are blocks of their own, the label a heading over them. Don't: the same kind beside its label in one row and under it in the next."
    >
      <SettingRowKindsSpecimen />
    </Block>
  );
}

function ChoiceRowNoChevronPattern() {
  return (
    <Block
      id="choice-row-no-chevron"
      title="A choice row has no chevron"
      rule="What a row's end says (patterns/settings.md): › goes to another view, ⌄ opens in place, nothing is a choice made in place. A choice row changes its value in place: the label in secondary text, then the value at the right end in the accent colour at the regular weight, and no chevron. The whole row is one button: a press anywhere on it opens the control, in a BottomSheet below 1024 px of window and in a Popover by the row from 1024 px; the (i) and the reset on the label's line stay buttons of their own. The label, the value's line, the note and an error let a press through to the row; the (i) keeps its 44 px touch target. The row lights under the pointer (--color-surface-raised-hover), darkens while pressed (--color-surface-chip) and takes the focus ring inside its edge; its name is the label, the value and Change. The retention grid's stacked rows are choice rows too. A notification panel's row and a table's row open under themselves: the disclosure's down caret, turned while open. A chevron stays only where a row goes somewhere: a settings menu entry opening its section, a card's title link, Storage on the System card, a summary row that opens a list in the panel's place with Back. Don't: value › on a row whose value changes in place."
    >
      <ChoiceRowNoChevronSpecimen />
    </Block>
  );
}

function ChoiceInlineWidePattern() {
  return (
    <Block
      id="choice-inline-wide"
      title="A choice that fits is drawn in its row"
      rule="On a wide window (from 1024 px) a choice that fits its row (the owner's case: three rules) is drawn in the row, at its right end, in place of the accent value: a SegmentedControl named by its row, a duration's amount in place when its option is picked, the row's number beside it. Fit is measured on the row at its widest (every option, the amount, the longest number), never decided by the screen, so picking an option never turns the row into a popover under the pointer; where it does not fit, the row opens the choice in a Popover as before, and on a phone or below 1024 px in a BottomSheet. A setting row's choice does the same through its own measure (SettingRow, placement right); the retention grid's rows measure with useFits. A row's inset is the same on the right as on the left. Don't: a popover opened for a choice of three that would have fitted in the row."
    >
      <ChoiceInlineWideSpecimen />
    </Block>
  );
}

function RetentionGridPattern() {
  return (
    <>
      <Block
        id="retention-grid"
        title="Retention grid"
        rule="The four keep rules of footage and nothing else (components.md, Added for the retention grid): continuous and event footage, each in high and low quality, as plain rows with hairlines between them and no boxes (RetentionGrid), under the RetentionTimeline, on the Retention page and a camera's Retention panel. Presets above the rows in space mode only (Standard, Events only, Saver; Custom shown when the grid matches none; pressing it puts back the last Custom grid of the visit, disabled while there is none). Quiet subheadings, Continuous (with Kept at its right end: off, the continuous rows read Not kept (events only)) and Events, over their two rows each; they open nothing. Each cell is a row button: its name left (Continuous, high quality), its rule right (Max allocated, Up to 12 h, Same as continuous) and, under it, in the text colour at the body size, what is kept now, then what is expected (27 d, 144 d expected; one number where they are shown alike; up to N when a cap binds; no figure on Same as continuous; never ≈); on the Retention page each camera is worked out on its own and a row reads what the shortest to the longest camera keeps now (12 to 51 d), what is expected added only while a change is not saved, so it agrees with every camera's panel; a Max allocated event row whose share gains no days over continuous footage says why in one short muted line under it (Share full at this camera's event rate; No events in the last week; on the Retention page only when true of every camera); no chevron: the whole row is the button, the rule in the accent colour, and it opens in place. On a wide window where the widest row fits, the rules are the row: a SegmentedControl named by the cell at its right end, Up to's amount in place and the number beside them, the inset the same on both sides (A choice that fits is drawn in its row). Otherwise a row opens its rule in a Popover by it on a desktop window and in a BottomSheet with Done below 1024 px: a SegmentedControl of its rules (Same as continuous on event cells only; no Max allocated on a continuous cell in time mode), Up to with a DurationField in hours or days, the problem under it. It keeps no state and saves nothing itself: a screen drives it through useRetentionGridEdit, and the Save bar saves the drafts it reports. Don't: the outlined 2×2 boxes, each estimate repeated with other numbers. Don't: the Retention page's numbers worked out for all cameras pooled into one (3 d / 11 d while one camera's own panel says 4 d / 14 d): a pooled share is a number no camera has. Don't: an event row silently showing continuous footage's days with no purple run and no word why."
      >
        <RetentionGridSpecimen />
      </Block>
      <Block
        id="retention-timeline"
        title="Retention timeline"
        rule="How long each kind of footage is kept, read only, between the presets and the retention grid's rows (RetentionTimeline). Back by dates: today at the right end, the far end the oldest footage kept; linear to 60 days, then the older days pressed together and hatched. Ticks are calendar steps in the server's zone and date order, every step of the size chosen kept (month or coarser where days are pressed), the year once where it changes; today's and the far end's labels give way to a step. One lane per quality, named as the rows, its one short line a date (since Nov 25), last 12 h for a capped lane, or on the global page the cameras' range (12 h to 4 d); the numbers stay in the rows. A lane is one run of colours: continuous footage (a muted teal), then the events kept apart beyond it; only footage kept now is drawn, what is expected is a number in the rows; continuous footage at least 14 px wide, nothing over it; By time: a dashed track to a dashed mark, 30 days set. A line for the shortest camera on the global page. A legend of at most three short keys, the marks short (Cap, Set, Older, Shortest camera), together and only when drawn. Each drawn thing but the hatching and the target has a tip, the shared ChartTooltip in its one-line form at the pointer's x, under its lane (above the low lane, off the dates), on hover or a tap until a tap elsewhere: its cell (Continuous, high quality) over one short line, 4 d, since Nov 25 on a continuous run, 7 d, Nov 9 to Nov 16 on an events run, Up to 12 h on a cap, Shortest camera over its reach; where Max allocated events gain no days and draw no run, the continuous run's line adds why (4 d, since Nov 25. Share full at this camera's event rate); on the Retention page a bar runs to the longest camera's reach, worked out camera by camera, never pooled; nothing takes the keyboard, the image's text says it all. A camera just added is drawn the same from its live bitrate until an hour is measured, and the one polite line under the lanes says Early estimate: it firms up after an hour of recording. Don't: a just-added camera left at Not estimated yet while its streams arrive, or its early estimate drawn another way. Don't: ages turned into dates, darker and paler keys, a sentence of numbers in the lane, a tip of its own kind, a sentence in a tip, or a tip that repeats a drawn label. Don't: a faint run for the room left or a forecast over past dates, which on a full disk reads as free space. Don't: a global lane drawn from all cameras pooled into one, or a lane with no event colour whose tip never says why."
      >
        <RetentionTimelineSpecimen />
      </Block>
      <Block
        id="retention-numbers"
        title="Retention numbers: per camera, and why events gain nothing"
        rule="The rows and the timeline say what the recorder keeps, and the recorder keeps each camera's event share and HQ split on its own. So the Retention page works each camera out on its own (cameraNumbers, its own settings and streams) and reads each row as the shortest to the longest camera (5 of 8 to 10 d, acrossCameras): every camera's own panel falls inside it. Now is the oldest footage any camera keeps. Before the cameras are read the rows say Not estimated yet, never a pooled number. A Max allocated event row whose share holds no more days than continuous footage (no event rate measured, or events at least the share of what the camera writes) shows continuous footage's days and no event colour; one short muted line under the row says why (Share full at this camera's event rate; No events in the last week; on the Retention page Share full at every camera's event rate, only when true of every camera), and the continuous run's tip adds the same. On a camera the Space split's summary names whose space it splits (This camera's space: HQ by time 30%, events 25%). Don't: global numbers from all cameras pooled into one (a number no camera has), or an event row silently repeating continuous footage's days."
      >
        <RetentionNumbersSpecimen />
      </Block>
      <Block
        id="retention-grid-knobs"
        title="Retention grid: no knobs beside it"
        rule="The timeline and the four rows alone say what is kept. The age limit is the global page's (and a camera's only while it has its own); the event mode, its days and quality are what the event rows write. Don't: the age limit and the event mode left as rows beside the grid: two more knobs that say what the rows say and can contradict them."
      >
        <RetentionKnobsSpecimen />
      </Block>
      <Block
        id="retention-grid-problem"
        title="Retention grid: a problem names its cell"
        rule="A cell the grid refuses is edged in the danger colour and its problem is the line under it, the cell's name first (Continuous, high quality: Up to 0 h is not a cap; choose Max allocated); the same problem stands under the length in its popover. Never a status line under the grid; Save stays off while a problem stands: useRetentionGridEdit holds the refused grid, reports no drafts and blocked, so nothing stale is saved and a change made cell by cell (the Fixed-days event row, high quality past low quality) ends valid."
      >
        <RetentionGridProblemSpecimen />
      </Block>
      <Block
        id="retention-screens"
        title="Retention grid on its screens"
        rule="On the global Retention page and a camera's Retention panel the grid stands in place of the day rows, the event footage mode, its days and quality, and a camera's age limit, under a Kept footage heading whose (i) says the four kinds and the longer-of rule; the settings search files all of them under that one heading, and a refusal or a link to one of its settings (a refusal of retention.cap_event_hq) focuses the cell that writes it. Retention reads from the whole to the part: Keep footage, then, in space mode and on the global page only, the Cameras row right under it (Same days | Same space, how the disk is shared between the cameras), a form row in the same columns, always in sight; then the timeline and the rows; then Space split, collapsed, its summary the split at a glance (HQ by time 30%, events 25%; on a camera This camera's space: HQ by time 30%, events 25%), its (i) one short line for each part: the HQ split row (By space | By time, the slider under the choice in the right control column on a wide window, and a muted line, HQ keeps 30% of time), then Events share while events are kept Max allocated. Moving the slider previews the timeline and the rows from the draft; no estimate cards of their own. The global age limit stays under it, in space mode only. A camera says the strategy as text (By space, set on the Retention page) and shows the age limit row, with its reset, only while it has its own. The scope's drafts are the grid's one record, read at every render, so a remount loses nothing: every report clears the grid's paths and writes exactly what it reports, recording.mode with them; while a cell has a problem the held grid is a draft too: Save stays off, its description says why (never a line beside it), and Discard drops it. A camera's own cell has its reset after its row, an edit of the cell to its inherited rule read as the global grid has it; a reset never changes the other cell, except when keeping it would make the row refused: then the whole row resets. Don't: the strategy as a toggle on a camera, the split's rows open beside the grid, the Cameras choice hidden inside Space split, or a whole-disk choice placed under per-camera rows."
      >
        <RetentionScreenSpecimen />
      </Block>
      <Block
        id="retention-global-choice"
        title="Retention grid: Global on a camera"
        rule="On a camera's Retention panel the preset row starts with Global: Global, Standard, Events only, Saver, Custom; the Retention page's row has no Global. Global is chosen while the camera holds none of the settings the grid writes (a recording mode counts only where it changes Kept: a camera's own Never stays the Recording rows'), and the rows show what it inherits. Pressing it takes every one of them back to inheriting, as each row's reset does: a draft the Save bar counts, sent as inherit. A preset or a row of the camera's own gives it its own values; one equal to the global value is no override, so picking the preset the Retention page has leaves Global chosen. Under By time there are no presets, so no Global: each row keeps its reset. Don't: a camera that inherits every row showing Standard chosen, as if it were set on the camera."
      >
        <RetentionGlobalChoiceSpecimen />
      </Block>
      <Block
        id="retention-order"
        title="Retention reads from the whole to the part"
        rule="Storage is how much space Bullseye has and what to do when the disk struggles; Retention is how that space is spent and how long things are kept, ordered from the whole to the part (patterns/settings.md): Keep footage, then Cameras right under it (in space mode, on the global page only, a form row in the same columns and control edge), then the kept footage rows, then Space split, the split inside a camera. Don't: a whole-disk choice placed under per-camera rows."
      >
        <RetentionOrderSpecimen />
      </Block>
    </>
  );
}

function SettingsPattern() {
  const { shape: wakeShape } = useWake();
  const [labels, setLabels] = useState<readonly string[]>(['person', 'vehicle']);
  const [wake, setWake] = useState<readonly string[]>(['motion']);
  const [codecs, setCodecs] = useState<readonly string[]>(['H265', 'H264']);
  const [mode, setMode] = useState('always');
  const [audio, setAudio] = useState(true);
  const [days, setDays] = useState('30');
  const saving = useConfirmation();
  return (
    <Block
      id="settings"
      title="Settings card"
      rule="Label left, control right. Explanations behind the (i). A card with its own Save puts it in the card's footer, under a hairline."
    >
      <SettingGroup
        title="Recording"
        info="How and when footage is written."
        footer={
          <>
            <Button
              variant="primary"
              confirmed={saving.confirmed}
              onClick={() => {
                saving.confirm('Saved');
              }}
            >
              Save
            </Button>
            <Button variant="link">Send a test</Button>
          </>
        }
      >
        <SettingRow label="Recording mode" info="Always records; Never keeps nothing.">
          <SegmentedControl
            label="Recording mode"
            options={[
              { value: 'always', label: 'Always' },
              { value: 'never', label: 'Never' },
            ]}
            value={mode}
            onChange={setMode}
          />
        </SettingRow>
        <SettingRow label="Record audio">
          <Switch label="Record audio" hideLabel checked={audio} onChange={setAudio} />
        </SettingRow>
        <SettingRow
          kind="choice"
          summary={
            labels.length > 0
              ? labels.map((l) => l.charAt(0).toUpperCase() + l.slice(1)).join(', ')
              : 'None'
          }
          label="Look for"
          labelFor="group"
          info="Some of a few: a checkbox per choice on the control's line."
        >
          {(ids) => (
            <Checklist
              labelledBy={ids.labelId}
              choices={[
                { value: 'person', label: 'Person' },
                { value: 'vehicle', label: 'Vehicle' },
                { value: 'animal', label: 'Animal' },
              ]}
              ticked={new Set(labels)}
              onTick={(choice, on) => {
                setLabels(on ? [...labels, choice] : labels.filter((label) => label !== choice));
              }}
            />
          )}
        </SettingRow>
        <SettingRow
          kind="block"
          label="Woken by"
          labelFor="group"
          info="One choice alone or a set of the others (AloneOrSomeSetting): Always or When woken by, the sources ticked under it and enabled only then; at least one stays ticked."
        >
          {(ids) => (
            <div role="group" aria-labelledby={ids.labelId}>
              <AloneOrSome
                shape={wakeShape}
                label="Woken by"
                value={[...wake]}
                onChange={setWake}
              />
            </div>
          )}
        </SettingRow>
        <SettingRow
          kind="block"
          label="Video codecs"
          labelFor="group"
          info="An ordered preference, most wanted first (RankedListSetting): drag a handle, or lift it with Space and move it with the arrows; the last row adds. Empty is a value of its own."
        >
          {(ids) => (
            <RankedList
              label="Video codecs"
              labelledBy={ids.labelId}
              choices={[
                { value: 'H265', label: 'H.265' },
                { value: 'H264', label: 'H.264' },
                { value: 'MJPEG', label: 'MJPEG' },
              ]}
              values={codecs}
              empty="Leaves the camera as it is"
              add="Add a codec"
              onChange={setCodecs}
            />
          )}
        </SettingRow>
        <SettingSubheading info="Rows most people never change.">Advanced</SettingSubheading>
        <SettingRow label="Days kept" note="High quality 4 of 30 d">
          <NumberField label="Days kept" hideLabel value={days} onChange={setDays} unit="days" />
        </SettingRow>
      </SettingGroup>
      <DoDont
        good={{
          example: <ModelRows />,
          why: "a compact list, like the Cameras page's table: a table row per model, grouped by what it is for under its module's own name; the name whole, never cut, and its use as a Badge, its state and size, and its action as a Button, a download's figure on its disabled button with Stop beside it (Installing said once, in its state); what it does, its version, its licence and its speed behind the row's chevron. Drawn here in the stacked Table, as a box narrower than 672 px draws it (its own pattern: the Cameras phone view is one dense row a camera); with room the same facts are columns, the version and output format on the name's muted second line, and the details leave them out.",
        }}
        bad={{
          example: <ModelCards />,
          why: '"the models take a lot of space in the UI as card rectangles": one big card per model, as many to a line as fit, the facts and the licence filling each.',
        }}
      />
      <DoDont
        good={{
          example: <HealthThresholdRows layer="camera" />,
          why: 'a camera’s Notifications tab holds the five health thresholds of its own (down after, unstable after and its window, gaps per hour, same problem within), each following the global value until set; how many cameras down together, and within how long, are the whole box’s and live on Settings › Notifications only.',
        }}
        bad={{
          example: <HealthThresholdRows layer="global" />,
          why: 'the group settings offered per camera: "cameras down together" is about Bullseye as a whole, so a camera’s own value has nothing to mean.',
        }}
      />
      <DoDont
        good={{
          example: <ModelRows modules={false} />,
          why: 'every model in the library, each with what installs it: Install, or "Upload the file to install" for a model with no download, never "refused".',
        }}
        bad={{
          example: <ModelChoice explained={false} />,
          why: '"model selection ui and features too poor": a radio list of file names, "refused" and a note line, with no way to add a model.',
        }}
      />
      <DoDont
        good={{
          example: <ModelSetRows />,
          why: "a module's set says how its module uses it with the detector's Badge, In use in the accent, Not in use neutral; a set is one choice: one row, its title, its models joined by the bracket, one size and one Use this model, disabled with its reason under it until every model of it is installed, Install both or Install the missing part beside it.",
        }}
        bad={{
          example: <ModuleModelRows said={false} />,
          why: '"I don\'t understand how to choose the working one": every model of a module "Installed", with no word of which one runs and no way to choose.',
        }}
      />
      <DoDont
        good={{
          example: <ModelSetRows />,
          why: 'the models of a set are installed and used together, so they are one block: the title, the bracket joining them, one size, one action.',
        }}
        bad={{
          example: <ModuleModelRows said />,
          why: 'one "Use this model" on the first row of a set only, nothing joining the rows: the button seems to choose one model, and the second row looks unchoosable (the model library until 2026-11-22).',
        }}
      />
      <DoDont
        good={{
          example: <ChosenModelRows truthful />,
          why: 'In use is the model the AI host runs (record truth): a chosen one it refused, or has not loaded yet, says Not loaded under its state, with no Use this model and no Remove; the model that runs offers Use this model to go back.',
        }}
        bad={{
          example: <ChosenModelRows truthful={false} />,
          why: 'In use on the model the settings name while the AI host refused it and the old one still runs: the page says what was asked for, not what runs.',
        }}
      />
      <DoDont
        good={{
          example: <ClockModes stacked />,
          why: 'three choices, or any long label or (i), one per line (RadioGroup decides); only two short words sit side by side.',
        }}
        bad={{
          example: <ClockModes stacked={false} />,
          why: 'radios that flow inline and wrap, so where a choice lands depends on how long the labels are.',
        }}
      />
      <DoDont
        good={{
          example: <WakeCellExample right />,
          why: 'in a table cell, the value in words on one line of a field (SelectField) opens a popover: Always or When woken by, the sources ticked under it (AloneOrSomeCell). A component only for what its components.md row says.',
        }}
        bad={{
          example: <WakeCellExample right={false} />,
          why: 'an exclusive option (Always) inside a multi-select, cut to "M..." in the cell: a Select multiple holds only values that combine.',
        }}
      />
      <DoDont
        good={{
          example: <WakeCellExample right start={['motion', 'camera_events', 'sound']} />,
          why: 'a field\'s value is one line: short words ("Camera events", "2 sources", "All sources"), the whole in its title, so the row keeps the table\'s 32 px.',
        }}
        bad={{
          example: (
            <div className={cx(styles.wakeCell, styles.fieldOverLines)}>
              <SelectField
                shown="Motion, camera events, sound"
                aria-label="Woken by on Gate: Motion, camera events, sound"
              />
            </div>
          ),
          why: "a field's value spread over several lines: the field grows, and every row of its table with it (the selector was too tall).",
        }}
      />
    </Block>
  );
}

/** The "Woken by" cell of the Intelligence table, right (a popover of two choices) and wrong (a multi-select holding Always). */
function WakeCellExample({
  right,
  start = ['motion', 'camera_events'],
}: {
  right: boolean;
  start?: string[];
}) {
  const [wake, setWake] = useState<string[]>(start);
  const { shape, words, short } = useWake();
  return (
    <div className={styles.wakeCell}>
      {right ? (
        <AloneOrSomeCell
          shape={shape}
          label="Woken by on Gate"
          value={wake}
          shown={short(wake)}
          words={words(wake)}
          onChange={setWake}
        />
      ) : (
        <Select
          label="Woken by on Gate"
          hideLabel
          multiple
          options={[{ value: 'always', label: shape.aloneLabel }, ...shape.choices]}
          values={wake}
          onToggle={(value, on) => {
            setWake((was) => (on ? [...was, value] : was.filter((one) => one !== value)));
          }}
        />
      )}
    </div>
  );
}

function ModulesPattern() {
  const [formats, setFormats] = useState<string[]>(['ru-car']);
  return (
    <Block
      id="modules"
      title="Modules"
      rule="A module's screens, menu entries, search filters and settings exist only while it is on. A module's tab on Settings › Intelligence is its one home (module settings tabs, 2026-11-23): its switch, the cameras it runs on, its own settings while it is on, what it shares (a sentence and a link to the core tab, never a copy), what it is and its data. Its switch reads On while it runs on any camera and names them when not all. Settings › Modules lists the modules and links to their tabs; a camera's own values stay in that camera's panel, a block only where the module runs, with an All cameras link to the tab; the tab's Cameras that differ, a Table of links, leads to each block. The slot (ModuleSettings) draws the rows from the manifest: off, nothing is drawn, not disabled."
    >
      <ModuleHomeSpecimen />
      <ScorePercentSpecimen />
      <ModuleSwitchReachSpecimen />
      <CamerasThatDifferSpecimen />
      <CameraBlockSpecimen />
      <ModuleSharedSpecimen />
      <DoDont
        good={{
          example: (
            <SettingRow kind="block" label="Plate formats" labelFor="group">
              {(ids) => (
                <RankedList
                  label="Plate formats"
                  labelledBy={ids.labelId}
                  choices={[
                    { value: 'ru-car', label: 'Russia, car' },
                    { value: 'xx-car', label: 'Another country, car' },
                  ]}
                  values={formats}
                  empty="None: every read is kept as unknown format"
                  onChange={setFormats}
                />
              )}
            </SettingRow>
          ),
          why: "a module's ordered preference (a ranked field spec) as the shared RankedList: first preferred, put in order by its handles, the last row adds the rest; empty said in words.",
        }}
        bad={{
          example: (
            <>
              <SettingRow label="Russia, car">
                <Switch label="Russia, car" hideLabel checked onChange={() => undefined} />
              </SettingRow>
              <SettingRow label="Priority">
                <NumberField label="Priority" hideLabel value="1" onChange={() => undefined} />
              </SettingRow>
            </>
          ),
          why: 'a list of on/off switches with a separate priority number: two controls for one ordered choice.',
        }}
      />
      <DoDont
        good={{
          example: (
            <>
              <SettingRow kind="block" label="Plate formats" labelFor="group">
                {(ids) => (
                  <RankedList
                    label="Plate formats"
                    labelledBy={ids.labelId}
                    choices={[
                      { value: 'ru-car', label: 'Russia, car' },
                      { value: 'de-car', label: 'Germany, car (Ä, Ö, Ü not read)' },
                      {
                        value: 'mn-car',
                        label: 'Mongolia, car (needs a Cyrillic reader)',
                        disabled: true,
                      },
                    ]}
                    values={formats}
                    empty="None: every read is kept as unknown format"
                    onChange={setFormats}
                  />
                )}
              </SettingRow>
              <SettingRow kind="block" label="Own plate formats" labelFor="group">
                <div className={styles.dsOwnFormats}>
                  <span className={styles.dsOwnFormat}>
                    <span>
                      Depot passes
                      <br />
                      <small>L 99 LL, region 9 9?</small>
                    </span>
                    <Badge tone="warning">Needs a Cyrillic reader</Badge>
                    <Button variant="link">Edit</Button>
                    <Button variant="link">Remove</Button>
                  </span>
                  <Button variant="secondary">Add a format</Button>
                </div>
              </SettingRow>
            </>
          ),
          why: "a format the reader cannot read listed but disabled, its words saying why; an admin's own formats a module's own row: each its name, its mask, a badge when the reader cannot give its letters, Edit and Remove, then Add a format, which opens a dialog.",
        }}
        bad={{
          example: (
            <>
              <SettingRow label="Plate formats">
                <span>Russia, car</span>
              </SettingRow>
              <SettingRow label="Own format mask">
                <TextInput
                  label="Own format mask"
                  hideLabel
                  value="L 99 LL"
                  onChange={() => undefined}
                />
              </SettingRow>
            </>
          ),
          why: "formats the reader cannot read hidden, so nobody learns why their country is missing; an own format's fields drawn inline in the card instead of a list and its dialog.",
        }}
      />
      <DoDont
        good={{
          example: (
            <EmptyState action={{ label: 'Open Modules', onClick: () => undefined }}>
              Object detection is off on every camera
            </EmptyState>
          ),
          why: 'detection off on every camera: Intelligence draws none of its cards, says so, and leads to its switch on the Modules settings page.',
        }}
        bad={{
          example: (
            <SettingGroup title="Detection">
              <SettingRow label="Object detection">
                <Switch
                  label="Object detection"
                  hideLabel
                  checked={false}
                  disabled
                  onChange={() => undefined}
                />
              </SettingRow>
              <SettingNote>Detection is off.</SettingNote>
            </SettingGroup>
          ),
          why: 'detection\'s card kept with its rows disabled and an "off" note: a setting with no working feature behind it is not shown.',
        }}
      />
    </Block>
  );
}

const DS_OPTIONS_CAMERAS = [
  { id: 'gate', name: 'Gate' },
  { id: 'yard', name: 'Yard' },
  { id: 'gantry', name: 'Gantry' },
];

function OptionsPattern() {
  const [columns, setColumns] = useState('auto');
  const [labels, setLabels] = useState('hover');
  const [seamless, setSeamless] = useState(true);
  const [dim, setDim] = useState(false);
  const [events, setEvents] = useState('alerts');
  const [picking, setPicking] = useState(false);
  const [eventsOpen, setEventsOpen] = useState(true);
  const [eventsPress, setEventsPress] = useState('camera');
  const [cameraFilter, setCameraFilter] = useState<CameraFilter>({ chosen: [], none: false });
  const columnsControl = (
    <SegmentedControl
      label="Columns"
      fill
      options={[
        { value: 'auto', label: 'Auto (3)' },
        { value: '1', label: '1' },
        { value: '2', label: '2' },
        { value: '3', label: '3' },
      ]}
      value={columns}
      onChange={setColumns}
    />
  );
  const eventsControl = (
    <Select
      label="Timeline events"
      hideLabel
      options={[
        { value: 'off', label: 'Off' },
        { value: 'alerts', label: 'Alerts' },
        { value: 'detections', label: 'Detections' },
        { value: 'all', label: 'All events' },
      ]}
      value={events}
      onChange={(event) => {
        setEvents(event.target.value);
      }}
    />
  );
  const labelsControl = (
    <SegmentedControl
      label="Labels"
      fill
      options={[
        { value: 'always', label: 'Always' },
        { value: 'hover', label: 'On hover' },
        { value: 'off', label: 'Off' },
      ]}
      value={labels}
      onChange={setLabels}
    />
  );
  const shown = cameraFilter.none
    ? []
    : cameraFilter.chosen.length === 0
      ? DS_OPTIONS_CAMERAS.map((camera) => camera.id)
      : cameraFilter.chosen;
  const hidden = DS_OPTIONS_CAMERAS.map((camera) => camera.id).filter((id) => !shown.includes(id));
  const picker = (
    <CameraFilterGroup
      plain
      cameras={DS_OPTIONS_CAMERAS}
      chosen={cameraFilter.chosen}
      none={cameraFilter.none}
      onChange={setCameraFilter}
    />
  );
  return (
    <Block
      id="options"
      title="Options panel"
      rule="A popover of choices (View options) is a settings stack: each setting its label 4 px over its control, every setting 16 px from the next (a switch line too), a hairline with 20 px each side between the groups, each group under a bold section-title heading. A long list is one summary row that opens its picker in the panel's place, with Back and Done."
    >
      <DoDont
        good={{
          example: (
            <div className={styles.optionsPanel}>
              <h3 className={styles.optionsTitle}>View options</h3>
              {picking ? (
                <SettingsPanel
                  title="Cameras"
                  onClose={() => {
                    setPicking(false);
                  }}
                >
                  {picker}
                </SettingsPanel>
              ) : (
                <SettingsStack>
                  <SettingsGroup title="This browser">
                    <Setting label="Columns">{columnsControl}</Setting>
                    <Setting label="Timeline events">{eventsControl}</Setting>
                    {events !== 'off' && (
                      <SettingSummaryRow
                        label="Cameras"
                        value={camerasSummary(DS_OPTIONS_CAMERAS, hidden)}
                        onOpen={() => {
                          setPicking(true);
                        }}
                      />
                    )}
                    <Setting>
                      <Switch
                        labelPlacement="start"
                        label="Events open their camera"
                        checked={eventsOpen}
                        onChange={setEventsOpen}
                      />
                    </Setting>
                  </SettingsGroup>
                  <SettingsGroup title="For everyone">
                    <Setting label="Labels">{labelsControl}</Setting>
                    <Setting>
                      <Switch
                        labelPlacement="start"
                        label="Seamless tiles"
                        checked={seamless}
                        onChange={setSeamless}
                      />
                    </Setting>
                    <Setting>
                      <Switch
                        labelPlacement="start"
                        label="Dim the picture while catching up"
                        checked={dim}
                        onChange={setDim}
                      />
                    </Setting>
                  </SettingsGroup>
                </SettingsStack>
              )}
            </div>
          ),
          why: 'One rhythm: 4 px label to control, 16 px between settings, a hairline and 20 px each side between the groups; the cameras as one row.',
        }}
        bad={{
          example: (
            <div className={styles.optionsPanel}>
              <h3 className={styles.optionsTitle}>View options</h3>
              <Groups>
                <Section title="This browser">
                  <Group label="Columns">{columnsControl}</Group>
                  <Group label="Timeline events">
                    {eventsControl}
                    {events !== 'off' && picker}
                  </Group>
                </Section>
                <Section title="For everyone">
                  <Group label="Labels">{labelsControl}</Group>
                  <Group>
                    <Switch
                      labelPlacement="start"
                      label="Seamless tiles"
                      checked={seamless}
                      onChange={setSeamless}
                    />
                    <Switch
                      labelPlacement="start"
                      label="Dim the picture while catching up"
                      checked={dim}
                      onChange={setDim}
                    />
                  </Group>
                </Section>
              </Groups>
            </div>
          ),
          why: '"Spacings inconsistent": a camera list that seems to belong to the choice above, switches packed tight, headings like labels.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.optionsPanel}>
              <Setting>
                <Switch
                  labelPlacement="start"
                  label="Events open their camera"
                  checked={eventsOpen}
                  onChange={setEventsOpen}
                  after={
                    <InfoTip about="Events open their camera" placement="bottom">
                      On: an event opens its camera at that moment. Off: the grid stays and every
                      camera plays from that moment.
                    </InfoTip>
                  }
                />
              </Setting>
            </div>
          ),
          why: 'A choice that is on or off is one switch, its default on: what off does is in the (i).',
        }}
        bad={{
          example: (
            <div className={styles.optionsPanel}>
              <Setting label="When you press an event">
                <SegmentedControl
                  label="When you press an event"
                  fill
                  options={[
                    { value: 'camera', label: 'Open its camera' },
                    { value: 'grid', label: 'Stay on the grid' },
                  ]}
                  value={eventsPress}
                  onChange={setEventsPress}
                />
              </Setting>
              <p>
                Stay on the grid moves every camera to the moment of the event, so you can see what
                the others showed at the same time.
              </p>
            </div>
          ),
          why: 'Two long choices and a line of copy for an on or off setting: the panel grows for one switch.',
        }}
      />
    </Block>
  );
}

/** The demo's feed: a few alerts, the zones of three cameras and the box's kinds, in memory. */
const DS_FEED_BOX = fakeFeedBox();
const DS_FEED_CLOCK = new ZoneClock('UTC', { clockFormat: '24h', dateFormat: 'dmy' });
const DS_FEED_CAMERAS = [
  { id: 'gate', name: 'Gate' },
  { id: 'yard', name: 'Yard' },
  { id: 'door', name: 'Door' },
];

/**
 * The narrow docked panel's rows (layout issues): a long rule's name on
 * two lines, and a rule named as its camera said once, with how long it lasted.
 */
const DS_NARROW_ALERTS: FeedRow[] = [
  ...FAKE_ALERTS,
  {
    ...(FAKE_ALERTS[1] as FeedRow),
    id: 'a-long',
    eventId: 'event-a-long',
    cameraId: 'yard',
    ruleId: 'rule-anywhere',
    ruleName: 'Objects anywhere in the yard after dark',
  },
  {
    ...(FAKE_ALERTS[1] as FeedRow),
    id: 'a-same',
    eventId: 'event-a-same',
    cameraId: 'door',
    ruleId: 'rule-door-only',
    ruleName: 'Door',
  },
];

function FeedPattern() {
  const loader = useMemo(() => new StillLoader({ fetch: mockStillFetch }), []);
  const [choice, setChoice] = useState<FeedChoice>('filter:dune');
  const listProps = {
    cameraName: (id: string | null) =>
      DS_FEED_CAMERAS.find((camera) => camera.id === id)?.name ?? '',
    clock: DS_FEED_CLOCK,
    leadInMs: 0,
    onPlay: () => undefined,
    loading: false,
    done: true,
    failed: false,
    onMore: () => undefined,
    now: FAKE_NOW,
    day: null,
  };
  return (
    <ApiContext value={DS_FEED_BOX.api}>
      <StillLoaderContext value={loader}>
        <Block
          id="feed"
          title="Feed"
          rule="The Feed's list (FeedList): critical alerts first under Critical, then the days; each row its picture with its time, the kind's pictogram and name, the rule (Critical in words) or the source, the camera on the grid and how long it lasted (a rule named as its camera is said once, with how long it lasted); every line the list's small type, only the kind bold, in the accent on Alerts; a rule's name takes two lines before its ellipsis; an alert's ⋯ is a MenuButton row action, drawn small, a finger's target on touch. In the narrow docked panel the pictures and day labels start at the date's edge and the scrollbar keeps its own gutter (ui/layout issues). The feed shows the saved filter chosen and nothing more (one Filter); it has no filter sheet of its own (a temporary filter nobody understood). Empty, it is an EmptyState naming the filter or the camera, with Show all events."
        >
          <div className={styles.stack}>
            <div className={styles.feedDemo}>
              <FeedList show="alerts" rows={FAKE_ALERTS} {...listProps} />
            </div>
            <p className={styles.caption}>
              The narrowest docked panel (one camera's, 264 px): the pictures start at the panel's
              edge, a rule's name takes two lines, a rule named as its camera is said once, and the
              ⋯ is a quiet row action.
            </p>
            <div className={styles.feedDemoNarrow}>
              <FeedList show="alerts" rows={DS_NARROW_ALERTS} {...listProps} />
            </div>
          </div>
        </Block>
        <Block
          id="empty-state"
          title="Empty state"
          rule="A list with nothing in it (EmptyState): a muted icon, one plain line naming what is empty, built from the filter or the camera and the time it reads (Nothing from Dune yet), and at most one action: a link that leads to something (Show all events, left out on All events), or with an icon a button that makes the first item here (Add a person). No full stop, never a loading text: a list still loading is its skeleton."
        >
          <DoDont
            good={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <FeedList
                    show="all"
                    rows={[]}
                    {...listProps}
                    emptyWords={feedEmptyWords(choice, 'Dune', 'Front door')}
                    {...(choice === 'all'
                      ? {}
                      : {
                          onShowAll: () => {
                            setChoice('all');
                          },
                        })}
                  />
                </div>
              ),
              why: 'It names what is empty and offers the way to something.',
            }}
            bad={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <p className={styles.caption}>No events yet.</p>
                </div>
              ),
              why: 'A bare line: which list, since when, and what now?.',
            }}
          />
          <h3 className={styles.sub}>A heading over a list that can be empty</h3>
          <DoDont
            good={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <h4 style={{ margin: 0 }}>On your network</h4>
                  <EmptyState icon={Cctv}>No new cameras found</EmptyState>
                </div>
              ),
              why: 'The heading names the place, so its empty state reads on from it (Add camera).',
            }}
            bad={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <h4 style={{ margin: 0 }}>Found</h4>
                  <p className={styles.caption}>No new cameras were found.</p>
                </div>
              ),
              why: 'a heading that names a result its empty state contradicts ("Found" feels strange).',
            }}
          />
        </Block>
        <Block
          id="connection"
          title="Connection"
          rule="While Bullseye cannot be reached (a restart, a deploy, the network), the app says it once, calmly, and tries again by itself (1, 2, 5, 10 s, then every 10 s). One place says the connection is lost: from 600 px up the top bar's health (Reconnecting), on a phone a muted strip under the top bar with a spinner (ConnectionBar), never both; one hidden live region says losing it and getting it back. The strip is a row of the shell's own: the screen starts under it, so it never covers the page or live video. The data a screen holds kept on screen, and where a screen has none a centred EmptyState (LoadFailure): Can't reach Bullseye, a muted line, a quiet Try now. When Bullseye answers every screen reads again. Back on another version: Bullseye was updated, with Reload, in the same strip (on a phone the one line Bullseye updated); never a reload by itself. The one exception: a screen whose code could not be fetched (a tab left open across an update) reloads the page by itself once, and only when the server sends a newer build; while Bullseye cannot be reached it says This screen could not be loaded, with Reload, and the shell stays. A real error (a 4xx, a refused action) keeps its own message."
        >
          <DoDont
            good={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <ConnectionContext value={DS_RECONNECTING}>
                    <ConnectionBar placement="inline" />
                  </ConnectionContext>
                  <Unreachable onRetry={() => undefined} />
                  <ConnectionContext value={DS_UPDATED}>
                    <ConnectionBar placement="inline" />
                  </ConnectionContext>
                </div>
              ),
              why: 'One calm word for the whole app, a centred state where there is nothing to show, and it comes back by itself.',
            }}
            bad={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <ErrorAlert>
                    The devices could not be loaded. The server could not be reached.
                  </ErrorAlert>
                  <Button>Try again</Button>
                </div>
              ),
              why: 'Red "server could not be reached" text on each screen while Bullseye restarts: alarming, said once per screen, and the user must press Try again on each.',
            }}
          />
          <h3 className={styles.sub}>A screen whose code could not be fetched</h3>
          <DoDont
            good={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <ErrorBoundary>
                    <CodeGoneSpecimen />
                  </ErrorBoundary>
                </div>
              ),
              why: 'The shell stays and the screen offers Reload. The page reloads by itself only when the server sends a newer build, and only once (staleBuild.ts).',
            }}
            bad={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <p className={styles.caption}>No internet. ERR_INTERNET_DISCONNECTED</p>
                </div>
              ),
              why: "A reload by itself while Bullseye is restarting or the phone is off its Wi-Fi: the installed app lands on the browser's offline page and stays there (PR 572 review, 2026-12-02).",
            }}
          />
          <h3 className={styles.sub}>When the event log is off</h3>
          <DoDont
            good={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <LogsOff reason="It has schema version 31 and this release knows 30: a newer release wrote it." />
                </div>
              ),
              why: 'Bullseye refused its event log at the start and keeps it as it is: faces, events and smart search say it in one calm line, the reason in the (i), and System, Health says how to fix it (PR 571 review, 2026-12-02).',
            }}
            bad={{
              example: (
                <div className={styles.feedDemoNarrow}>
                  <ErrorAlert>The people could not be loaded. Service Unavailable.</ErrorAlert>
                </div>
              ),
              why: 'Each screen its own red error for one cause, with no reason and nothing to do about it.',
            }}
          />
          <h3 className={styles.sub}>One place says the connection is lost</h3>
          <DoDont
            good={{
              example: (
                <div className={styles.connectionDemo}>
                  <span className={styles.caption}>From 600 px</span>
                  <DsConnectionTopBar words />
                  <span className={styles.caption}>On a phone</span>
                  <DsConnectionTopBar words={false} />
                  <ConnectionContext value={DS_RECONNECTING}>
                    <ConnectionBar placement="inline" />
                  </ConnectionContext>
                </div>
              ),
              why: "From 600 px up the top bar's health says Reconnecting, alone. On a phone its words give way to an icon, so the strip under the top bar says it instead.",
            }}
            bad={{
              example: (
                <div className={styles.connectionDemo}>
                  <span className={styles.caption}>From 600 px</span>
                  <DsConnectionTopBar words />
                  <ConnectionContext value={DS_RECONNECTING}>
                    <ConnectionBar placement="inline" />
                  </ConnectionContext>
                </div>
              ),
              why: 'The strip and the top bar’s Reconnecting shown together: the same thing said twice.',
            }}
          />
          <h3 className={styles.sub}>A strip under the top bar, never a notice over live video</h3>
          <DoDont
            good={{
              example: (
                <div className={styles.connectionPhone}>
                  <DsConnectionTopBar words={false} />
                  <ConnectionContext value={DS_UPDATED}>
                    <ConnectionBar placement="inline" phone />
                  </ConnectionContext>
                  <div className={styles.connectionTile}>Gate</div>
                </div>
              ),
              why: 'On a phone, one short line in its own row under the top bar: Bullseye updated, Reload. The screen starts under it, so it covers nothing.',
            }}
            bad={{
              example: (
                <div className={styles.connectionPhone}>
                  <DsConnectionTopBar words={false} />
                  <div className={styles.connectionTile}>
                    Gate
                    <span className={styles.connectionOver}>
                      Bullseye was updated. Reload to get the new version.{' '}
                      <Button variant="link">Reload</Button>
                    </span>
                  </div>
                </div>
              ),
              why: 'A notice over live video: the long sentence wraps and hides the camera it floats on.',
            }}
          />
        </Block>
      </StillLoaderContext>
    </ApiContext>
  );
}

/** The Rules tab over an in-memory box: its day-one rules, the built-in one among them. */
const DS_RULES_API = createApiClient({ fetch: createMockControlPlane().fetch });

/**
 * The right end of the app's top bar while Bullseye is away, at either width whatever the page's
 * own (HealthIndicator picks its words by the window): the muted dot, then "Reconnecting" from
 * 600 px up, the icon on a phone.
 */
function DsConnectionTopBar({ words }: { words: boolean }) {
  return (
    <div className={styles.connectionTopBar}>
      <StatusDot tone="neutral" />
      {words ? <span>Reconnecting</span> : <Icon icon={TriangleAlert} size="sm" />}
    </div>
  );
}

/** The Connection rule's specimens: a box that is away (never answers), and one back updated. */
const DS_RECONNECTING = createConnection({ probe: () => new Promise<boolean>(() => undefined) });
DS_RECONNECTING.report('unreachable');
const DS_UPDATED = createConnection({
  probe: () => Promise.resolve(true),
  version: 'old',
  readVersion: () => Promise.resolve('new'),
  reload: () => undefined,
});
DS_UPDATED.report('unreachable');
DS_UPDATED.report('reached');
const DS_ADMIN: Me = {
  id: 'admin',
  name: 'Admin',
  email: null,
  level: 'full',
  permissions: [...PERMISSIONS],
  isAdmin: true,
  mustChangePassword: false,
};

/** A public filter as an administrator edits it: the editor, Notify me and its Rules. */
const DS_PUBLIC_FILTER: SavedFilter = {
  ...DS_FILTER,
  id: 'ds-door',
  name: 'Entrance door',
  visibility: 'public',
  ownerUserId: null,
  conditions: {
    version: 1,
    all: [
      { kind: 'label', include: ['person'], leaveOut: [], minConfidence: 0.6 },
      { kind: 'dwell', zones: [{ name: 'Porch' }], seconds: 10 },
    ],
  },
};

function FiltersPattern() {
  return (
    <ApiContext value={DS_RULES_API}>
      <MeContext value={DS_ADMIN}>
        <Block
          id="filters"
          title="Filters"
          rule="The Events page's left column: the filters in the one grouping (System, Mine, Shared, then each module's own group such as Face lists; a hairline between groups, each but System under its label; a module's filter never under Shared), the selected one's editor under it: the conditions (each kind its own fields; a stateful one says it counts from when it was made; hidden cameras said and kept), one page of setting cards: Where (the cameras), What (the objects as chips, each added condition its own card with Remove) and Then (Notify me and Notify others, each a switch on its card's title line with its settings as rows under it; the rules for everyone), the name with who sees it as a quiet select on its line, the preview's quiet line under the name, and one foot: Delete filter, Save as copy and Save (patterns/filters.md)."
        >
          <div className={styles.feedDemo}>
            <FilterEditor
              filter={DS_PUBLIC_FILTER}
              cameras={[]}
              search={{ cameras: [], sources: [], types: [] }}
              onSavedAs={() => undefined}
              onChanged={() => undefined}
              onDeleted={() => undefined}
            />
          </div>
        </Block>
        <Block
          id="subscription"
          title="Subscription"
          rule="Notify me and My subscriptions: channels (push, e-mail), the level (critical says it arrives as important in the browser), the break, quiet hours and the pause; Leave only where the policy allows it."
        >
          <div className={styles.feedDemo}>
            <SubscriptionForm value={null} onSave={() => Promise.resolve()} />
          </div>
        </Block>
      </MeContext>
    </ApiContext>
  );
}

function PlayerControlsPattern() {
  return (
    <Block
      id="player-controls"
      title="Player controls"
      rule="The clip player (ClipPlayer, in a dialog, a sheet or a pane): borderless icon buttons, all one --size-control square (44 px on touch), play/pause the only filled one. One playback row: play/pause, frame back, frame forward and the speed (a 1× button with a small list) on the left; the sound and the quality (one HQ/LQ chip that toggles) on the right. Elapsed / length beside the bar, the clock on its hover and in the details. Previous, next, Download and Open in timeline in the frame's header. Every button has a tooltip with its key. An event's window is its start less the camera's pre-roll to its end plus the post-roll, the event in the accent; it plays from the lead-in before the event (Start events earlier by), never before the window, and Home goes to the window's start."
    >
      <PlayerControlsSpecimen />
    </Block>
  );
}

function AnalysisReplayPattern() {
  return (
    <Block
      id="analysis-replay"
      title="Analysis replay"
      rule="A replay of one camera's span through its analysis. Over the picture (ReplayOverlay, the video's dark colours): motion as a light heat on its cells, each kept box in a solid line with its label and score, each dropped box dashed and muted with its reason in words on hover or a tap, weak detections dotted and off until their chip is on, track numbers with a confirmed tick and a reported dot, zones as outlines with their names. One chip per layer (ReplayLayerChips). In the replay's panel (ReplayStrip; the timeline steps aside while a panel is docked): motion against the wake line, when the detector was woken and by what, a tick per detector frame, the best score against Least score, track bars with a confirm tick and a report dot, no footage in the offline gray; only the span asked for, never the pre-roll; it fills in as the batches come, with no progress words; a tap seeks the player."
    >
      <ReplaySpecimen />
    </Block>
  );
}

function AnalysisReplayPanelPattern() {
  return (
    <Block
      id="analysis-replay-panel"
      title="Analysis replay panel"
      rule="An administrator's replay of a span (ReplayPanel, a SidePanel: docked, a sheet when stacked, in the camera settings' place). Opened from the clip bar's Analysis replay (disabled past the longest replay, the cap on its tooltip) or an event's in the events dialog. The summary first, in sentences; then the strip, the layer chips, the stream used with Main stream at full size, the settings used, Try other values (the camera Detection group's own rows and a Select of the installed detectors, the live model first and chosen by default; never saved, the live model never changed, and a muted line says so when another model is chosen), the notes and the known differences. The settings used and the summary's first sentence name the model the replay ran on. Replay again waits while a replay runs: no progress words. Before the first footage its tooltip says why it waits (its own model still to load, or live cameras keeping the detector busy), never a line of its own. A failure is a Callout --space-under-title under the span line, as content sits under a heading. Don't: the Callout touching the span line. Closing the panel, even while the replay starts, cancels it and frees Bullseye for the next one; the same user starting again takes their own replay over, and only another user's replay is named as busy."
    >
      <ReplayPanelSpecimen />
    </Block>
  );
}

function PictureSwapPattern() {
  return (
    <Block
      id="picture-swap"
      title="Picture swap"
      rule="A picture is replaced only by a loaded one (a phone's slow drag flickered the background between two pictures). The grid's scrub preview and the keyframes of 32× and above load and decode the next picture off the screen and draw it over the last on one canvas (HeldPicture); the canvas is shown only once it holds a picture and is never cleared between two; a picture that comes late or cannot be decoded is dropped and the last one stays. Never an <img> whose address is swapped in place, and never a loading text."
    >
      <PictureSwapSpecimen />
    </Block>
  );
}

function AutotrackPattern() {
  return (
    <Block
      id="autotrack"
      title="Autotrack settings"
      rule="A PTZ camera's Autotrack is its own card under PTZ (patterns/settings.md, What a feature still needs): what the camera still needs is one warning Callout, its sentence and a link per need (ActionLinks); Measure response asks first in a ConfirmDialog (the camera moves for about twenty seconds, seen by everyone), closes on Start and is busy on its button, then its figures as a KeyValueList; a choice the camera has not shown it can do is not offered; the rare rows go under Advanced. Follow automatically, for an admin, is a picker of the filters that cover the camera, saved at once as the filter's rule (patterns/settings.md, A choice that is a rule on a filter)."
    >
      <AutotrackSpecimen />
    </Block>
  );
}

function PrivacyMaskPattern() {
  return (
    <Block
      id="privacy-mask"
      title="Privacy mask"
      rule="A privacy mask is blacked out wherever its camera's picture is shown (a privacy mask over everything): PrivacyMaskLayer, the last child of the box that holds the picture, in --color-privacy-mask, opaque black in both themes, with an edge of the same black so no rim is blended; it moves with the digital zoom and covers the held frames and keyframes too. While a player does not know the masks yet, the whole picture is black. Pictures Bullseye makes (stills, the zone editor's picture, best frames, exports) carry the same black, burned in on the server. In the zone editor a privacy mask is drawn as it will show, black with its edge in its colour, and its form says what it does in place of size and labels. A camera that turns takes none yet."
    >
      <PrivacyMaskSpecimen />
    </Block>
  );
}

function ZonesPattern() {
  return (
    <Block
      id="zones"
      title="Zones and masks"
      rule="Zones are places, masks hide (patterns/devices.md, Zones tab). The kind is a SegmentedControl of Zone, Object mask, Motion mask and Privacy mask. A zone carries no labels, hours, priority or push: its Used by row lists the filters I may use that refer to it, one link a line, then the link button Make a filter for this zone, which opens a new filter on Events with the camera and the zone chosen, saved only by its Save. An object mask's Hides is a Checklist of the types, none for every type. Saving zones never makes, changes or removes a filter. A dragged corner snaps to another shape's corner, else its edge, else the picture's edge, a ring on the target; Alt places it freely."
    >
      <ZonesSpecimen />
    </Block>
  );
}

function PtzStepsPattern() {
  return (
    <Block
      id="ptz-steps"
      title="Click to move that the camera ignores"
      rule="Click to move on a camera whose steps do not turn it (patterns/settings.md, Click to move that the camera ignores): Bullseye checks a click by the camera's position, or by its picture where the position does not change, tries its steps once more, then turns it by short timed turns. Click to move stays, called approximate in its own name and hint (Click to move, approximate), never a mark on the picture. The camera's PTZ group has a Click to move row: how a click turns it, as Bullseye saw it, and Try steps again (a Button, busy on itself) wherever what was seen took its steps away. A camera nothing turns has no Click to move and no Pick a target, and its Autotrack card says so as the one need, a warning Callout with no fix (This camera can't turn, so it can't follow.), never the switch's usual needs; a camera turned by short turns has a note that following is rougher. Don't: an Approximate badge with no why and no way back, the usual needs on a camera that cannot turn, or Pick a target offered for it."
    >
      <PtzStepsSpecimen />
    </Block>
  );
}

function NoWayHomePattern() {
  return (
    <Block
      id="ptz-no-way-home"
      title="A camera Bullseye can't bring home"
      rule="A PTZ camera with no way home (noWayHome: it can't say where it points and its own home did not pass the test; patterns/settings.md, A camera with no way home): Bullseye has no home for it and never follows with it. Its PTZ card has one SettingNote above the return home row, saying its home is set in the camera's own app; the row stays, its (i) saying Bullseye sends nothing and counts the camera home once it has been left alone that long, so it should match the camera's own return; while it is 0, a warning Callout under it says to set it, or the zones stay paused after every move until someone presses It's home, resume zones on Live. Its Autotrack card is one SettingNote, Can't follow: Bullseye has no home for this camera, no switch, no badge, no other row. Live has no Home button and no Pick a target for it; presets, the pad and Click to move stay. After a move Bullseye sent, Live says Zones resume in m:ss in one chip with It's home, resume zones inside it, until the idle time passes with no move. Don't: an Experimental switch, a Home button or Pick a target on such a camera, or zones paused until someone remembers It's home, resume zones."
    >
      <NoWayHomeSpecimen />
    </Block>
  );
}

function PtzSwitchPattern() {
  return (
    <Block
      id="ptz-switch"
      title="A camera that can't move has no PTZ controls"
      rule="PTZ controls (ptz.enabled, per camera only; patterns/settings.md, A camera that can't move has no PTZ controls): the first row of a camera's PTZ card wherever the camera reports PTZ, an OnOffSetting saved with the panel's save bar, on by default. Saved off, the camera counts as fixed everywhere: the PTZ and Autotrack cards give way to the switch and one line, PTZ is off for this camera; Live has no PTZ button, pad, presets, Pick a target or follow chip; no autotrack, follow rule or move home runs, and its zones never pause as away. The camera's Overview says Reports PTZ (switched off). Switched off away from home, it goes home first, or stays position unknown, its zones paused until It's home, resume zones; every move of it is refused. A camera with a privacy mask can't be switched on again, and shows No PTZ with a privacy mask over its picture instead of a pad. Don't: PTZ controls on a camera that can't move. The self-test counts a move only where the camera's position or picture changed: a camera that took its moves and showed neither says not checked, could not confirm, with diagonal not checked, and Live offers it nothing that turns it (no pad, zoom, taps, Click to move or Pick a target); its card keeps the test and the switch. Don't: passed for a move nothing was seen to make."
    >
      <PtzSwitchSpecimen />
      <PtzNotSeenSpecimen />
    </Block>
  );
}

function AnalysisBudgetPattern() {
  return (
    <Block
      id="analysis-budget"
      title="Background analysis and re-analysis"
      rule="Settings › Intelligence › Background analysis, while a module of recorded footage is on: the backlog per camera and module, and re-analysing footage in a card with its runs and a two-step dialog. Background work has no quota: no meter of a budget, no held count, no per-camera budget. A module's switch, state and resources are on its tab of Settings › Intelligence, whose rows are compact (patterns/settings.md, Background analysis; a module's own hint is in its specimens)."
    >
      <Tier2Specimen />
    </Block>
  );
}

function ResultRingPattern() {
  return (
    <Block
      id="result-ring"
      title="A result's ring under the day heading"
      rule="A result's ring is drawn outside its box: the selected card's accent edge 2 px out (it plays in the pane), a focused card's ring 4 px. The day heading is sticky, opaque and on top, so the list under it starts a ring's reach (--space-1) below it, in the list's own room (it scrolls away), never in the heading's: every first-row card shows its whole ring, by pointer or keyboard, and what scrolls up still goes under the heading. Don't: the list flush under the heading, where the selected card's top edge is missing; nor the selected card raised over the heading, or a heading with no background."
    >
      <ResultRingSpecimen />
    </Block>
  );
}

function TurnedEventPattern() {
  return (
    <Block
      id="camera-turned"
      title="Camera was turned"
      rule="An event seen while its PTZ camera was turned away from home (patterns/events.md, Camera was turned): a filter's zone stood for the whole picture, so its details say “Camera was turned; the zone was not checked” as the What row's detail, its muted second line (on a phone's sheet, a muted line of its own). Its card and its row say nothing of it: the note is for the opened event only. Don't: the note under every card in the grid, a turned-camera event that looks like a zone event, a zone name, a badge, or a middle dot."
    >
      <TurnedEventSpecimen />
    </Block>
  );
}

function AiLoadPattern() {
  return (
    <Block
      id="ai-load"
      title="AI load"
      rule="System, AI load (patterns/system.md, AI load): a row for the detector and each module, measured by the AI service around every job. Its state is a dot and a word (Active now success, Loaded info, Idle neutral, Failed and Stuck danger, far over its usual a warning dot with quiet words after the state); CPU and accelerator in seconds a minute, memory, work, skipped, and the day as a Sparkline. A row opens onto its other facts, the module's own figures and its charts over the day. A chart's tooltip lists its series as they are drawn at that moment, highest first; one at 0 is under every one that has a height. Don't: a TimeChart in a cell, a coloured state word, or Accelerator 0 s/min listed above CPU 17.5 s/min."
    >
      <AiLoadSpecimen />
    </Block>
  );
}

/* A week by the hour, fixed so the page builds the same each time. */
const WEEK_START = Date.UTC(2026, 10, 16, 14, 0);
const WEEK_STEP = 60 * 60_000;
const WEEK: readonly number[] = Array.from(
  { length: 169 },
  (_, i) => 30 + 14 * Math.sin((i / 24) * 2 * Math.PI) + 4 * Math.sin(i / 5),
);
const WEEK_LOAD: readonly number[] = WEEK.map((v) => v / 15);
/* A fixed zone and clock, so the specimen reads the same for every viewer. */
const WEEK_FORMATS: BoxFormat = { zone: 'UTC', clockFormat: '24h', dateFormat: 'mdy' };

function WeekChart() {
  return (
    <Card title="CPU">
      <TimeChart
        label="CPU"
        startMs={WEEK_START}
        stepMs={WEEK_STEP}
        areas={[{ key: 'cpu', label: 'CPU', color: 1, values: WEEK }]}
        line={{ key: 'load', label: 'Load average', color: 5, values: WEEK_LOAD }}
        leftUnit="%"
        timeFormats={WEEK_FORMATS}
      />
    </Card>
  );
}

function TimeAxisPattern() {
  return (
    <Block
      id="time-axis"
      title="Time chart, time axis"
      rule="TimeChart's time axis (patterns/system.md, Time axis and the day): start, middle and end. Every time in the server's zone, clock and date order. Within one day the time alone. A span over 24 h, or one across midnight, writes the day before the time on every tick, in the tooltip and in the chart's read-out name: Nov 16, 14:00, the day in the date order of Settings; on a chart narrower than 420 px the day sits over the time. Don't: times without a date on a 7 d chart, or a date on a chart within one day."
    >
      <DoDont
        stacked
        good={{
          example: (
            <div className={styles.stack}>
              <WeekChart />
              <div className={styles.phoneFrame}>
                <WeekChart />
              </div>
            </div>
          ),
          why: 'a 7 d chart: each tick carries its day, on one line where the chart is wide, the day over the time at a 390 px phone.',
        }}
        bad={{
          example: (
            <div className={styles.timeAxisBad} aria-hidden="true">
              <span>14:00</span>
              <span>02:00</span>
              <span>14:00</span>
            </div>
          ),
          why: 'times without a date on a 7 d chart: nobody can tell which day a point is.',
        }}
      />
    </Block>
  );
}

function JurisdictionPattern() {
  return (
    <>
      <Block
        id="jurisdiction-preset"
        title="Jurisdiction preset"
        rule="Settings, General (patterns/settings.md, A jurisdiction preset is a radio list, each marked Unverified), admins only: ChoiceSetting look radios, No preset first, then each preset the server lists, one per line, its warning Badge Unverified inside the label (Radio badge) until a qualified person has checked it, its (i) what it suggests and why. Once another preset is chosen, the row's note says what Save changes, a line per value (Keep faces of unknown people for: 14 days to 3 days), only values still at their starting value; the presets' notice is a SettingNote under the row. Don't: a Select (four choices that each need a sentence), Unverified only in the (i), or no word of what Save changes."
      >
        <JurisdictionSpecimen />
      </Block>
      <Block
        id="beyond-preset"
        title="A save beyond a preset"
        rule="Any settings save bar, global or a camera's panel (patterns/settings.md, A save beyond a preset asks in the save bar): a 409 beyond-preset keeps the change unsaved and asks in the bar's notice, each value with what the preset suggests (also at its row), Save beyond the preset (primary, waiting on itself) and Keep editing. Confirmed, the same change is sent with confirmBeyondPreset and audited with both values. Don't: the value quietly put back to the preset, a status line, or a lock."
      >
        <BeyondPresetSpecimen />
      </Block>
    </>
  );
}

function UpdatesPattern() {
  return (
    <Block
      id="updates"
      title="Updates"
      rule="Settings, System, Updates (2026-11-26; patterns/system.md, Updates), admins only: a KeyValueList of the running version, the last check (Couldn't check for updates its muted second line, never a banner) and the newest release with its Release notes link to GitHub; then Update now, a primary Button asked first in a ConfirmDialog that says recording pauses, busy on the button while the updater works, or the steps by hand ready to copy, with why in a sentence. How the last update ended is one Callout in words for each of five: updated, rolled back (the earlier version is back and the backup is kept), interrupted (nothing changed, Try again in Update now's place), failed (danger) and refused (nothing stopped). Check now is busy on its button, never status text. A development build says Development build. Updates come from its own deploy, with no button. A newer release is said to admins in the shell's one strip (ShellStrip, after the connection): Bullseye 0.2.0 is available., Release notes, Details and a hide for that version; a failed update comes first (The update to Bullseye 0.2.0 failed., Details, hidden per attempt). Automatic updates: a ChoiceSetting Off | Notify | Install under Check for updates, Notify by default, with Window starts at (ClockSetting) and Wait after a release (NumberSetting, days) under Install; without the updater Install is disabled, the row's own note saying Install needs the updater, which is not running.; Last automatic update is a KeyValueList row (Rolled back from 0.2.0, its time the muted second line), and an outcome the schedule asked for opens its Callout with Automatic update.; each automatic outcome (installed, rolled back, failed) is also a notice, Automatic update ended, for admins alone, never a strip or a toast of its own. Don't: status words beside the button or the choice, a Callout in place of the row's note, a second strip, the notice to anyone else, a reason joined to a time with a colon, a middle dot or the box."
    >
      <UpdatesSpecimen />
    </Block>
  );
}

function HealthStripPattern() {
  return (
    <Block
      id="health-strip"
      title="Camera health strip"
      rule="The camera panel's Health (recording health, 2026-11-23; patterns/devices.md, Overview): a SegmentedControl of 24 hours, 7 days and 30 days, one bar of spans after the pressure strip's pattern, each as wide as its share of the range: recording in the accent, low quality only in the accent made softer, down in danger, keeps dropping in warning, no footage left empty. Each span tells its words, its times and how long in a ChartTooltip on hover, a tap or Tab. Under it a KeyValueList: availability with a muted line saying it is judged by the current recording setting (Not recorded for a camera set to record nothing), stream drops and footage lost. At most 120 spans: spans narrower than 1/59 of the range fold together; a fold of several states is Several states, its tooltip listing each state's exact time. Don't: a TimeChart for the strip, availability without saying how it is judged, a tab stop for every short drop, or a middle dot."
    >
      <HealthStripSpecimen />
    </Block>
  );
}

function TopBarOrderPattern() {
  return (
    <Block
      id="top-bar-order"
      title="The top bar's right end"
      rule="On a tablet or a desktop the top bar's right end reads, left to right: the mode (Home mode), the health (the camera warning), the theme, what the screen puts in its end slot (Live's View options, then Full screen), and the account last, at the far right end (components.md, TopBar). TopBar's account prop holds the user menu after the end slot, so a screen's controls never land after it. On a phone the theme and the account are in More, so the bar ends with the screen's controls. Don't: the avatar in the middle, before View options and Full screen."
    >
      <TopBarOrderSpecimen />
    </Block>
  );
}

function ModeButtonPattern() {
  return (
    <Block
      id="mode-button"
      title="Home and Away in the top bar"
      rule="The mode button (components.md, ModeButton): in the top bar before the health indicator, a borderless button with the mode's icon and words, House Home mode or DoorOpen Away mode (never the bare name: a site may be called Home), its tooltip the reason (Away, switched by Usera, until 18:00); on a phone the icon alone, a 44 px target named Mode: Away. Its box is there from the first frame: skeletons while the mode is asked, and if it could not be read, the button disabled with the reason on its tooltip; never an empty gap that moves the health indicator. It is a mode, never a status: no dot, no warning tone. It opens a Popover (a BottomSheet on a phone): the state line; for a user who may switch, Home | Away (a SegmentedControl, the focus on it), How long (a RadioGroup: Until the schedule changes (18:00), the default, or Until I change it; hidden when no change is ahead), the primary Switch to Away, busy until Bullseye answers, the popup closing on success; a refusal is marked on the button that asked (saveFailure: its ring, the reason on its tooltip and in its description, its label kept), the popup staying open, never an ErrorBlock or a Try again; Back to the schedule while a switch holds, its refusal marked the same way. A view-only user sees the state line only. Don't: the mode as a coloured badge or dot beside the health indicator; a one-tap flip with no hold choice; Mode · Away."
    >
      <ModeButtonSpecimen />
    </Block>
  );
}

function HairlinePattern() {
  return (
    <Block
      id="hairline"
      title="A hairline is the hairline token"
      rule="Every divider, rule and edge of one line takes --border-width (foundations.md, Lines); a sheet never writes 1px solid. designSystem.test.ts refuses it."
    >
      <HairlineSpecimen />
    </Block>
  );
}

function TouchTargetPattern() {
  return (
    <Block
      id="touch-target"
      title="A finger's target is the touch-target token"
      rule="A target that is not a control (a chip's remove, a grip, a pad cell, a phone's menu row) is at least --size-touch-target, 44 px; a control grows by itself on touch (--size-control). Never 44px written out (README rule 10); designSystem.test.ts refuses it."
    >
      <TouchTargetSpecimen />
    </Block>
  );
}

function ZeroCountPattern() {
  return (
    <Block
      id="zero-count"
      title="A zero takes no state colour"
      rule="A count of cameras or problems in a state takes that state's colour only while it is above zero; a zero is plain text (README rule 8: colour carries meaning)."
    >
      <ZeroCountSpecimen />
    </Block>
  );
}

function TitleCountPattern() {
  return (
    <Block
      id="title-count"
      title="A count follows its title"
      rule="Every heading with a count is one part, TitleCount: the title in bold, then the count in regular weight, muted and tabular, --space-2 after it (Cameras 10, Health 3, Results 50+). Never in brackets, never the count first in words. A zero is said unless nothing to count is the calm state: then hideZero leaves the title alone (Health, not Health 0). A page title, a Card's count and a Collapsible's count all draw it, a row's count its Count figure; designSystem.test.ts refuses a class named like a count in any other sheet unless it only places a Count."
    >
      <TitleCountSpecimen />
    </Block>
  );
}

function LabelBudgetPattern() {
  return (
    <Block
      id="label-budget"
      title="A label is three words at most"
      rule="A setting's label names it in three words at most, with one figure on its row; what it limits, its range and when it applies go in its (i) (writing.md, Short)."
    >
      <LabelBudgetSpecimen />
    </Block>
  );
}

function SurfaceRadiusPattern() {
  return (
    <Block
      id="surface-radius"
      title="One radius per surface kind"
      rule="What groups or floats (setting group, System card, side panel, modal, toast, menu, popover, callout, sheet) takes --radius-card, 8 px; a control, tile, thumbnail or chip takes --radius-control, 4 px (foundations.md, Radii). designSystem.test.ts lists the surface classes."
    >
      <SurfaceRadiusSpecimen />
    </Block>
  );
}

function ContentFitsPattern() {
  return (
    <Block
      id="content-fits"
      title="Content fits its container"
      rule="Nothing is drawn past its container, nothing is cut without a way to read it, and words keep at least 4 px from a drawn edge (layout.md, Words and their containers). Checked with long names and with every text a third longer, as another language makes it."
    >
      <FitSpecimen />
    </Block>
  );
}

function ModalActionsPattern() {
  return (
    <Block
      id="modal-actions"
      title="A dialog's footer fits at every width"
      rule="ModalActions (components.md, Modal): the buttons in one row, each filling its share, the primary last. Where they do not fit (a phone, a long translation) the row wraps and each button keeps its words on one line. Labels are short verbs that say what happens. Don't: buttons that run past the dialog's edge, the last one cut off."
    >
      <ModalActionsSpecimen />
    </Block>
  );
}

function ThemeMenuPattern() {
  return (
    <Block
      id="theme-menu"
      title="The theme in the top bar"
      rule="The top bar's theme (ThemeToggle; components.md), and the same button in the phone's More: a quiet round icon button that opens a MenuButton menu of values, System, Light and Dark, the choice in force checked. Its icon is the choice: Monitor for System, Sun for Light, Moon for Dark; its name and tooltip Theme: System. Opened from the keyboard the focus starts on the choice; the arrows move, Enter or Space picks, Escape or Tab closes and gives the focus back. It is the one choice of Settings › General › Theme, kept in this browser. Don't: a one-press flip between light and dark, which throws System away."
    >
      <ThemeMenuSpecimen />
    </Block>
  );
}

function ModeSchedulePattern() {
  return (
    <Block
      id="mode-schedule"
      title="Settings, Modes: the schedule"
      rule="Settings › Modes (admins, after Notifications; patterns/settings.md, Modes): the Schedule card is one WeekScheduleField, captioned Painted hours are Away, the server's zone named on a muted second line; the rest of the week is Home, and an empty grid is no schedule (Home all week). The card's own Save in its footer, off until an edit, busy while Bullseye answers, a refusal its ring with the reason; Discard after it while edited. Saved whole, never as each hour is painted. Don't: a third mode for the night; a grid that saves itself; Saved as status text."
    >
      <ModeScheduleSpecimen />
    </Block>
  );
}

function ModeAutotrackPattern() {
  return (
    <Block
      id="mode-autotrack"
      title="Settings, Modes: automatic autotrack"
      rule="Settings › Modes, Automatic autotrack (patterns/settings.md, Modes): after the Schedule, a row per mode (Home, Away), each a SegmentedControl As usual | Off | On of the mode's own autotrack.enabled; As usual is no value, so each camera's Autotrack decides. Only automatic follows (a filter's, Everything's) read it; a click on a picture follows in every mode, which the card's (i) says. The card's own Save in its footer, off until an edit, busy while Bullseye answers, a refusal its ring; Discard after it while edited. Don't: a switch per mode, which cannot say as without a mode."
    >
      <ModeAutotrackSpecimen />
    </Block>
  );
}

function ModeCaptionPattern() {
  return (
    <Block
      id="mode-caption"
      title="A mode's value on a setting's own row"
      rule="A mode value changes what Bullseye does at a time the page cannot show, so the setting's own row says it (patterns/settings.md, Modes): the Autotrack row, on the global card and a camera's, keeps its stored value and gets a muted line under the switch, Home: off, Away: on., then Set in Modes, a link to Settings › Modes (ModeCaption). Drawn only when some mode sets the value, and only for admins, who alone read the modes. Don't: a mode's value edited inline on the Autotrack card; silent inheritance, the row saying only that it follows the global setting."
    >
      <ModeCaptionSpecimen />
    </Block>
  );
}

function ApiTokensPattern() {
  return (
    <Block
      id="api-tokens"
      title="Settings, API: access tokens"
      rule="Settings › API (patterns/settings.md, API): for admins, a Table of the access tokens programs use Bullseye with. Name with what the token may do under it, Cameras, Expires with a Badge near its end and past it, Last used; on a phone Name and Expires alone. A press on a row opens its SidePanel: what it may do in whole words, its last refusal only when there is one, and Extend, Replace, Activity and Revoke. New token opens one form that begins with Read alone, says what each right shows behind an (i), and names the risk of plain HTTP before there is a key. The key is shown once, whole, in a dialog of its own with Copy, which waits there for the program's first use. Don't: the key shown again, in the list or anywhere after that dialog."
    >
      <ApiTokensSpecimen />
    </Block>
  );
}

function ModeConditionPattern() {
  return (
    <Block
      id="mode-condition"
      title="Filters: the Mode condition"
      rule="A filter's Mode card (patterns/filters.md, What): after the Schedule, always on the page, a tick per mode (Home, Away) in a CheckboxTree under All modes, Any or Any of these on the title line. Nothing ticked is no condition, any mode; one or more is the condition, which matches the mode the event started in (an event keeps it after a switch). All modes is not the same as none: events from before modes existed have no mode and match no tick. No Only | All except. Don't: Mode drawn as hours."
    >
      <ModeConditionSpecimen />
    </Block>
  );
}

function ListConditionPattern() {
  return (
    <Block
      id="list-condition"
      title="Filters: On a list"
      rule="A filter's On a list card (patterns/filters.md, What): one card for every module with lists, drawn by the core. A block row per module, labelled with its group's label, its lists a CheckboxTree, any of those ticked. A module with none yet has an EmptyState that opens the page they are made on; lists that could not be read say so with Try again; a list I am not shown is kept and counted. A list's own filter shows its list ticked and locked; a second list in it can be taken off. Don't: a list card per module; a condition a module offers with no card."
    >
      <MeContext value={DS_ADMIN}>
        <NamedConditionSpecimen kind="list_match" />
      </MeContext>
    </Block>
  );
}

function NameConditionPattern() {
  return (
    <Block
      id="name-condition"
      title="Filters: By name"
      rule="A filter's By name card (patterns/filters.md, What): the sibling of On a list, the same card with the people and things every module knows by name. A block row per module, labelled as its manifest's byName says (People, Vehicles), any of those ticked. None yet, unread and hidden are as On a list has them; one I am not shown is counted and kept, never given away by its id. Don't: a card per module, as a person and a car in two cards would both have to match."
    >
      <MeContext value={DS_ADMIN}>
        <NamedConditionSpecimen kind="identity_match" />
      </MeContext>
    </Block>
  );
}

function ModeFiltersPattern() {
  return (
    <Block
      id="mode-filters"
      title="Settings, Modes: the filters that check the mode"
      rule="Settings › Modes, Filters that check the mode (patterns/settings.md, Modes): a read-only list of the filters with a Mode condition (in an OR group too; never other users' private ones), each a link to its editor on Events in ActionLinks; while they are read a skeleton line, a refusal a danger Callout with Try again, and none an EmptyState saying where a mode is ticked. Don't: a filter's mode edited here."
    >
      <ModeFiltersSpecimen />
    </Block>
  );
}

function SuggestedSetupPattern() {
  return (
    <Block
      id="mode-suggested"
      title="Settings, Modes: set up as suggested"
      rule="Settings › Modes, Set up as suggested (patterns/settings.md, Modes): in the foot of Filters that check the mode, a secondary button that asks first in a ConfirmDialog: what it makes (Perimeter at night: Home, 22:00 to 07:00, the places picked; Any person: Away, a person, its footage marked as event footage, and what that keeps now: its share by default, nothing longer while event footage is Same as continuous, or the fixed days; automatic autotrack off in Home and on in Away where unset), then the perimeter picked in CameraPlaces, required: Set up is off until then, the reason on it (confirmDisabledReason). Busy until Bullseye answers, a refusal on Set up, the dialog closing on success. Once both filters are there, a muted line says so in place of the button. Under it, always, the line that the notification matrix is not changed. Don't: a switch that hides the setup, or a perimeter guessed as every camera."
    >
      <SuggestedSetupSpecimen />
    </Block>
  );
}

function HealthProblemsPattern() {
  return (
    <Block
      id="health-problems"
      title="System, Health"
      rule="System, Health (recording health, 2026-11-23; patterns/system.md, Health): the open problems on top, a row each: a StatusDot of its severity, the camera (or Server) in bold and the problem's kind, the server's sentence, then a muted line of how long it has lasted, its drops and its lost footage, joined by commas. A warning has Dismiss, busy while it is sent; the row leaves once it is done. Below, History: camera, problem, severity and time, a Table from a tablet up and the same rows on a phone; the latest 5 rows, then a secondary Load more (waiting) for 5 more, gone when nothing is left, back to 5 on any filter or time change; the severity dot's column 24 px wide. Don't: Dismiss on an error, a red row for a dismissed warning, a middle dot, every History row of the range at once, or a severity column with no width, taking a share of the spare width so Problem starts mid-table."
    >
      <HealthProblemsSpecimen />
    </Block>
  );
}

function TrickPlayPattern() {
  return (
    <Block
      id="trick-play"
      title="Drag preview"
      rule="The grid's drag preview and 32× to 128× show the cameras' own keyframes, which Bullseye sends as recorded and the browser decodes (scrubbing by the handle was slow). Ten moments a second, the next keyframes fetched in the drag's direction, a moment within a keyframe's span already here costing no request. A camera the browser cannot decode (H.265 in some browsers), or a browser without WebCodecs, keeps Bullseye's stills at four a second. The release plays the exact moment in the video."
    >
      <TrickPlaySpecimen />
    </Block>
  );
}

function FollowPattern() {
  return (
    <Block
      id="follow"
      title="Follow on Live"
      rule="A PTZ camera that follows (patterns/live-timeline.md, Follow on Live): Pick a target (Lucide Target) is a picture mode beside Click to move, off whenever the page opens, and the two exclude each other; it never switches autotrack. In the badge's place, without opening PTZ, a chip says the camera's Follow automatically (Auto-follow: off, everything or the filter, an admin's read); while a follow runs the badge says Following once with Stop, and a chip beside it only the target and who started it (Person, started by Usera). The only mark on the picture is the bracket on the target, four accent corners in the zoom layer, dashed while it is not seen for a moment. Following stands at the top right of the tile for every viewer, in the tile's one picture badge (.pictureBadge, as LQ), Following (rule: Dune people) when a filter started it; Stop beside it in the one-camera view, for a user with PTZ, busy on the button. The end is said once in the badge's place as the PTZ notice itself (.ptzNotice), a Stop or a take-over once the name of who did it is known, then goes. A camera Bullseye can't bring home (no position, no working home) that Bullseye moved has one sign, for a user with PTZ: a small warning dot on the PTZ button, on the wide bar and in the phone row alike, named PTZ, zones paused, its tooltip Zones resume in 1:23 (Resuming zones, Zones paused); a camera with no PTZ button shows nothing. Live only. Don't: zones status drawn over the picture (a chip under the camera's name, over its own clock). Don't: words or an action for it (a status beside the time, a popover, a line in the PTZ controls, a row in More's sheet)."
    >
      <FollowSpecimen />
      <FollowPickSpecimen />
      <FollowStuckSpecimen />
    </Block>
  );
}

function PhoneRowPattern() {
  return (
    <Block
      id="phone-row"
      title="One camera on a phone"
      rule="On a phone held upright one camera is the picture at the full width with nothing over it, one fixed row (live: the speaker, Hold to talk, PTZ, LQ/HQ and “⋯”; Playback: the speaker, −10s, play/pause, +10s, the speed and “⋯”, with no empty slot), then the time scroller standing up in the rest of the height. A finger on the scroller or its event cards only scrolls it, the picture plays on, and a tap plays. The playhead rests a fifth from the top, its pill with the time; scrolled out of view it leaves a pill at the edge that brings it back, and dragged itself it takes the picture along. Nothing lies over the event cards. Each event beside the scale is a card, one button as high as its picture (16:9, --size-phone-card-picture wide): the picture, then the kind's glyph and name in bold, the time to the second and how long it lasted (on the grid, the camera too); a tap plays from the start less the pre-roll; the card the playhead is in is marked with the accent edge on its tint; events that would overlap fold into one card that says how many and their kinds. One head row stands above the tape: All and a chip for each kind with events (at most three, the most frequent, fewer where the row is narrow), the event filter last, then the calendar, one Live (pressed while live, Back to live in Playback) and zoom out and in. PTZ puts a panel in the scroller's place: Click to move and Pick a target as chips, the notice line, the round pad with zoom beside it and the presets as chips. Full screen, Talk settings, clip, case, camera settings, debug and help are rows of the “⋯” sheet, and in Playback Quality and PTZ too. Don't: a scroll that takes the picture along. Don't: two Live controls. Don't: buttons floating over the tape. Don't: a bare picture with no words, too small to hit. See patterns/live-timeline.md, One camera is, top to bottom, and The standing scroller."
    >
      <PhonePlayerSpecimen />
    </Block>
  );
}

function StreamFallbackPattern() {
  return (
    <Block
      id="stream-fallback"
      title="Stream fallback"
      rule="A stream fallback is shown on the quality switch, never as a caption sentence. The caption keeps the name and the status. In the one-camera view the chosen HQ or LQ stays selected with a warning dot; its tooltip and description give the reason in one plain sentence, and picked again it retries (“Pick HQ again to retry” is part of the description). On one camera's phone row LQ/HQ itself carries the dot and says why in its name (“Picture quality, main stream couldn't start”), and the reason is one short muted line over the picture right above the row: a touch screen has no tooltip. A main stream that is only slow to start is said by the dot alone (its sentence on the tooltip, the description and the switch's name): the main stream takes over by itself. Don't: “Main stream is slow to start. Showing the sub stream.” written into the bar, widening it. A grid tile shows a small LQ badge at its top right with the same reason as its tooltip and name."
    >
      <StreamFallbackSpecimen />
    </Block>
  );
}

function InfoBesidePattern() {
  return (
    <Block
      id="info-beside"
      title="An (i) beside what it explains"
      rule="An InfoTip follows its field, label or title at --space-2 in the same row. The box that holds a field is as wide as the field (a SearchField keeps its 248 px layout width), never stretched so that the (i) is pushed past an empty stretch of the row."
    >
      <InfoBesideSpecimen />
    </Block>
  );
}

function CaseClipsPattern() {
  return (
    <Block
      id="case-clips"
      title="A case's clips"
      rule="A case's clips are a line, oldest first, or a grid of cards, switched as Events' results are (list | grid, a SegmentedControl of two icons at the clips' top right; the choice kept in the browser; a phone always the line). Every clip shows Bullseye's picture of it (StillImage, 16:9, its time chip): beside its row on the line, --size-case-picture wide, or across the top of its card, the cards at least --size-case-card wide. A click on the picture plays the clip; the row's Play, download and remove stay, and the note under it."
    >
      <CaseClipsSpecimen />
    </Block>
  );
}

function CaseClipHeadPattern() {
  return (
    <Block
      id="case-clip-head"
      title="A case clip's head"
      rule="A clip's head, on the line and on a card: the date on the first line, and under it one muted line with the clip's length, the camera (its icon and name) and the quality kept (HQ or LQ on a subtle Badge, as the clip's quality has always been marked), spaced by the layout, no separators; Play, download and remove as one group at the right, centred on the two lines, or under them as a group where the row is too narrow; the date never wraps. A long camera name is shortened on that line with its whole name as the tooltip; the date and the quality never are. Nothing sits on the date's row but the date and the actions. Where retention took the clip's own quality, the badge carries why (an InfoTip area over it, its tip the sentence of what is kept, on hover, focus or a tap); no sentence under the actions repeats it, so every card's note starts level."
    >
      <CaseClipHeadSpecimen />
      <CaseClipQualitySpecimen />
    </Block>
  );
}

function CasePlayerPattern() {
  return (
    <Block
      id="case-player"
      title="A case's player"
      rule="A case's clip plays in the clip player (ClipPlayer). A clip added from an event keeps that event, and its player has Open event in the header's actions, after Add to case: the header's own icon button (ListVideo, the Events area's icon), named Open event, its tooltip Open the event this clip was added from. It opens the event on the Events page, with its details and the module's actions (Find similar). On a phone the case's player has no Add to case, so the sheet's title, the camera's name, keeps its room. A clip of a time range has no event and no Open event, not a disabled one; an event is never guessed from overlapping times."
    >
      <CasePlayerSpecimen />
    </Block>
  );
}

function UserFeaturesPattern() {
  return (
    <Block
      id="user-features"
      title="Features in the user panel"
      rule="A user's panel has a Features group after Level (and Custom's permissions), before the cameras (permissions layer 1). Each feature Bullseye offers, the core's Cases and each module's while it is on, is its name over a SegmentedControl of three, No access, View and Manage, filling the panel's width, and one quiet line under it saying what the chosen level lets them do. Picking a level shows every feature at that level's default, which is what is saved; a level picked for a feature after it stays. An admin's panel says Admins manage every feature. and offers no choice. Don't: a tick per feature, a Select, or features in the camera permission tree: the cameras say whose footage, the features say what they may do with it."
    >
      <UserFeaturesSpecimen />
    </Block>
  );
}

function StillFallbackPattern() {
  return (
    <Block
      id="still-small-empty"
      title="A picture slot with no picture"
      rule="StillImage with no picture (PR 467): at 96 px and wider the slot says the camera and the time, and a moment with no recording says so. Narrower (a face at 56 or 72 px, a list member's 40 px), the words would be cut to a letter or two, so the slot shows one muted glyph, centred (ImageOff, or VideoOff for no recording); its words stay its accessible name. The slot measures itself (a container query), so every caller gets this at any size. A caller with its own chips on the picture's corners (the timeline strip: kind badge, +N) or its words beside it passes overlaid: the slot is drawn as a picture, on the thumbnail's dark base with a muted glyph and the time chip at the bottom right, and writes no words. Every empty slot has that dark base, never the lighter gray. An event with no recording shows the picture kept of its object when there is one, with a VideoOff glyph before the time in its chip, and never plays over it. Don't: the words squeezed into a small slot, or run under the kind badge and +N; an empty tile while a picture is kept."
    >
      <StillFallbackSpecimen />
    </Block>
  );
}

function LowQualityPattern() {
  return (
    <Block
      id="timeline-low-quality"
      title="Low quality only on the timeline"
      rule="Where a camera recorded its sub stream and not the main stream it should have (recording health, 2026-11-23; patterns/live-timeline.md), the track draws its muted shade, half as wide and softer than recorded, and a pointer resting there is told Low quality only. A camera that records only its sub stream has none: what it records is all it should. Don't: a coloured band for low quality, which reads as a fault, or a middle dot in the tooltip."
    >
      <LowQualitySpecimen />
    </Block>
  );
}

function LiveStepPattern() {
  return (
    <Block
      id="live-step-back"
      title="Step back from live"
      rule="The wide live bar of the one-camera view has Playback's back step button right after play/pause. A click plays the recording that far back (10 s at first); resting on it, holding it or Up opens the steps, 1 s to 10 min, without the frame (a remembered frame step is 10 s live). The step is Playback's own, its memory shared. The left arrow steps back the same way, Shift and the left arrow a minute; the right arrow does nothing live, and the wide bar has no forward step. On a phone held upright, Pause and the step back are the first rows of live's ⋯ sheet."
    >
      <LiveStepSpecimen />
    </Block>
  );
}

function CameraSwipePattern() {
  return (
    <Block
      id="camera-swipe"
      title="Swipe between cameras"
      rule="On a phone held upright one camera's picture swipes to the next camera, live and in Playback. A drag left goes to the next camera in the grid's order, right to the previous; it stops at the first and the last with a rubber-band, never wrapping. Only a drag past a quarter of the width and within 30 degrees of horizontal switches; a steeper one is the page scrolling. The picture follows the finger and slides out over --motion-switch-fade, cut under reduced motion. Zoomed in, in full screen, with one camera, or while a panel or calibration is open, a drag is not a swipe. Playback keeps its moment, live stays live. Dots at the picture's foot show where the camera is for 1.5 s after a switch or a drag; past nine cameras only a screen reader hears the position."
    >
      <CameraSwipeSpecimen />
    </Block>
  );
}

function CameraPickerPattern() {
  return (
    <Block
      id="camera-picker"
      title="Camera picker"
      rule="On a phone held upright one camera's name stands in the top bar with a ▾, in the title's place, live and in Playback: never a row of its own over the picture. A press opens a bottom sheet, Cameras, with every camera in the grid's order as a tile in two columns, its latest still over its name, the current one marked. A press on another closes the sheet and switches as a swipe does: Playback keeps its moment, live stays live. Escape gives the focus back to the name. The tablet, the desktop and a phone held sideways keep the page's title."
    >
      <CameraPickerSpecimen />
      {/* patterns/live-timeline.md, Deleted cameras in Playback (2026-11-23). */}
      <DeletedCamerasSpecimen />
    </Block>
  );
}

function LiveGridFillPattern() {
  return (
    <Block
      id="live-grid-tiles"
      title="Live grid tiles"
      rule="The Live grid's tiles always keep 16:9: the columns share its width, each tile as wide as its column, each row as tall as its tiles, from the top left, nothing between the rows but the gap. Where rows sharing the room's height keep the cells within 10% of 16:9 (1.6 to 1.96), they fill it exactly; otherwise rows taller than the room scroll, and shorter leave the rest of the room under them. One row never scrolls: the room's height caps its tiles, the spare room on the right. Fit, Fill and Stretch matter for a stream that is not 16:9. On Auto, the count with the biggest cells that shows every camera without scrolling, else the biggest height-capped tiles, so Auto never scrolls while some count shows every camera; View options' Auto (N) is always that count."
    >
      <LiveGridFillSpecimen />
    </Block>
  );
}

function TalkPattern() {
  return (
    <Block
      id="talk"
      title="Talk settings"
      rule="This browser's microphone and voice shaping, with a test that meters the voice and plays it back as the camera would get it. An options panel in the live view's popover or a phone's sheet; setting rows on the General settings page."
    >
      <div className={styles.stack}>
        <TalkSettingsPanel />
      </div>
    </Block>
  );
}

function FeedbackPattern() {
  return (
    <Block
      id="feedback"
      title="Feedback"
      rule="Quiet, where the eye already is, gone when seen. A save shows on its Save button and is only read out, never a toast; a result away from the eye that tells something new is a toast; the first load is a skeleton (on a timeline, a block over 3 min old too: under 1 min it is drawn, then drawn and asked again), never a loading text; empty is an EmptyState."
    >
      <div className={styles.stack}>
        <Toast title="Camera added">
          <ToastRow done icon={CircleCheck}>
            Dune
          </ToastRow>
        </Toast>
        <div className={styles.panel}>
          <EmptyState>No detections today</EmptyState>
        </div>
      </div>
    </Block>
  );
}

/** The two shapes of an error (patterns/feedback.md, Error), each against the way the owner flagged (2026-11-22). */
function ErrorMessagesPattern() {
  return (
    <Block
      id="error-messages"
      title="Error messages"
      rule="Two shapes, never raw red text. A block error (a form, a dialog, a finder) is an ErrorBlock: a danger icon and one short title in the danger colour, then the reason and the hint as secondary text under the title's words; one hint is a sentence, a list only for two or more steps. A status line (under a timeline, in a player or a bar) is a StatusLine: one muted line with a small warning mark, red only when the person must act. A Callout stays a soft box of one sentence and a link."
    >
      <div className={styles.stack}>
        <DoDont
          good={{
            example: (
              <ErrorBlock
                title="No camera answered at that address"
                detail="Nothing answered on port 8080."
                hints={[
                  'Check the address and the port, that ONVIF is switched on in the camera, and that this server can reach it.',
                ]}
              />
            ),
            why: 'one red title; the reason and the hint read as normal text under its words.',
          }}
          bad={{
            example: (
              <div className={styles.dontError}>
                <strong>No camera answered at that address</strong>
                <div>Nothing answered on port 8080.</div>
                <ul>
                  <li>
                    Check the address and the port, that ONVIF is switched on in the camera, and
                    that this server can reach it.
                  </li>
                </ul>
              </div>
            ),
            why: 'two red lines in a row, then a bulleted list of one item, each with its own indent.',
          }}
        />
        <DoDont
          good={{
            example: (
              <ErrorBlock
                title="Recording cannot start yet"
                hints={['Main stream: The stream did not connect.']}
              />
            ),
            why: 'a single hint is a sentence.',
          }}
          bad={{
            example: (
              <div className={styles.dontError}>
                <strong>Recording cannot start yet</strong>
                <ul>
                  <li>Main stream: The stream did not connect.</li>
                </ul>
              </div>
            ),
            why: 'a one-item bulleted list.',
          }}
        />
        <DoDont
          good={{
            example: <StatusLine>The footage could not be loaded. Trying again.</StatusLine>,
            why: 'under a timeline, a muted line with a small mark: the app is already trying again.',
          }}
          bad={{
            example: (
              <p className={styles.dontRedLine}>The footage could not be loaded. Trying again.</p>
            ),
            why: 'raw red text under a player, for a state nobody has to act on.',
          }}
        />
      </div>
    </Block>
  );
}

const DS_SPECIMEN_FILTERS = ['Front door', 'Dune cars', 'Bakery'];

/** One of the filter rules on the shared `DoDont`: its title over the pair, the Don't's why in the owner's words. */
/** A player's picture waiting on the box: the last frame (here a dark box), the spinner over it. */
function PictureBusySpecimen() {
  const { busy, mark } = usePictureBusy(true);
  return (
    <span className={styles.doDontPicture} aria-busy={busy || undefined}>
      {mark}
    </span>
  );
}

function FilterDoDont({
  title,
  why,
  good,
  bad,
}: {
  title: string;
  why: string;
  good: ReactNode;
  bad: ReactNode;
}) {
  return (
    <>
      <h3 className={styles.sub}>{title}</h3>
      <DoDont
        good={{ example: good, why: 'As the filter list and editor draw it.' }}
        bad={{ example: bad, why }}
      />
    </>
  );
}

/**
 * The Events page's Notifications tab (the approved design): the icon tile of
 * the box's own notices, SwitchRow's list form, and the old flat raw-name list as the Don't.
 */
function NotificationsTabPattern() {
  const [on, setOn] = useState<Record<string, boolean>>({ offline: true, gate: true });
  const flip = (key: string) => (checked: boolean) => {
    setOn((was) => ({ ...was, [key]: checked }));
  };
  const old = (rows: readonly ReactNode[]) => (
    <div className={styles.doDontSpecimen}>
      {rows.map((row, at) => (
        <div key={at} className={styles.doDontSpecimenRow}>
          {row}
        </div>
      ))}
    </div>
  );
  return (
    <Block
      id="notifications-tab"
      title="Notifications tab"
      rule="Everything that can notify me, grouped: Bullseye (its own notices, each with its icon tile), then System, Mine, Shared, Other people's; or by camera. A row: the name in plain words, the urgency under it (an override's channels too), the last time it fired, a switch; an off row is quieter. A press opens its panel: Send a test, Pause 1 h, Edit the filter (patterns/events.md)."
    >
      <h3 className={styles.sub}>Icon tiles: Bullseye&rsquo;s own notices only</h3>
      <div className={styles.row}>
        <IconTile icon={VideoOff} tone="danger" />
        <IconTile icon={Video} tone="success" />
        <IconTile icon={HardDrive} tone="warning" />
        <IconTile icon={PowerOff} tone="danger" />
        <IconTile icon={ServerCrash} tone="warning" />
      </div>
      <DoDont
        good={{
          example: (
            <div className={styles.row}>
              <IconTile icon={SignalZero} tone="neutral" />
              <IconTile icon={Signal} tone="neutral" />
              <IconTile icon={Activity} tone="neutral" />
              <IconTile icon={SignalMedium} tone="neutral" />
              <IconTile icon={Film} tone="neutral" />
              <IconTile icon={Clapperboard} tone="neutral" />
              <IconTile icon={CircleDashed} tone="neutral" />
              <IconTile icon={CircleCheckBig} tone="neutral" />
              <IconTile icon={Unplug} tone="neutral" />
              <IconTile icon={Network} tone="neutral" />
            </div>
          ),
          why: 'the health notices in the Bullseye group, each problem and its end: one tone, a pictogram of its own for every row.',
        }}
        bad={{
          example: (
            <div className={styles.row}>
              <IconTile icon={Film} tone="neutral" />
              <IconTile icon={Video} tone="neutral" />
              <IconTile icon={Film} tone="neutral" />
              <IconTile icon={Video} tone="neutral" />
            </div>
          ),
          why: 'two rows with the same pictogram (low quality and gaps, and their ends): with one tone, nothing tells them apart.',
        }}
      />
      <h3 className={styles.sub}>Rows</h3>
      <DoDont
        good={{
          example: (
            <ul className={notificationsTabStyles.list} aria-label="Notification rows, a specimen">
              <li className={notificationsTabStyles.item}>
                <SwitchRow
                  label="Camera offline"
                  detail="Critical"
                  meta="22:14"
                  leading={<IconTile icon={VideoOff} tone="danger" />}
                  checked={on.offline === true}
                  quiet={on.offline !== true}
                  onOpen={() => undefined}
                  onChange={flip('offline')}
                />
              </li>
              <li className={notificationsTabStyles.item}>
                <SwitchRow
                  label="Gate"
                  detail="Normal, e-mail only"
                  meta="12 d"
                  checked={on.gate === true}
                  quiet={on.gate !== true}
                  onOpen={() => undefined}
                  onChange={flip('gate')}
                />
              </li>
              <li className={notificationsTabStyles.item}>
                <SwitchRow
                  label="Motion (camera alarms)"
                  detail="Off"
                  checked={on.person === true}
                  quiet={on.person !== true}
                  onOpen={() => undefined}
                  onChange={flip('person')}
                />
              </li>
            </ul>
          ),
          why: 'Groups, plain names, the urgency under the name, a muted time and a switch; a tile for Bullseye’s own notices only.',
        }}
        bad={{
          example: old([
            <span key="h">What notifies me</span>,
            <span key="a">onvif_profile_t.motion Push, normal Change</span>,
            <span key="b">Gate Push, normal Notify me</span>,
          ]),
          why: 'No flat list of raw names with "Push, normal" on every row and Change or Notify me links.',
        }}
      />
      <h3 className={styles.sub}>A camera&rsquo;s Notifications tab</h3>
      <DoDont
        good={{
          example: (
            <ul className={notificationsTabStyles.list} aria-label="A camera's rows, a specimen">
              <li className={notificationsTabStyles.item}>
                <SwitchRow
                  label="Camera offline"
                  detail="Critical, 2 other people subscribed"
                  meta="22:14"
                  leading={<IconTile icon={VideoOff} tone="neutral" />}
                  checked={on.offline === true}
                  quiet={on.offline !== true}
                  onOpen={() => undefined}
                  onChange={flip('offline')}
                />
              </li>
              <li className={notificationsTabStyles.item}>
                <SwitchRow
                  label="Gate cars"
                  detail="Off"
                  checked={on.cars === true}
                  quiet={on.cars !== true}
                  onOpen={() => undefined}
                  onChange={flip('cars')}
                />
              </li>
            </ul>
          ),
          why: 'The same rows, only those Bullseye says can notify about this camera; a press opens the row’s panel on Events › Notifications, where its filter is edited. An administrator reads how many others each one notifies.',
        }}
        bad={{
          example: old([
            <span key="a">Gate cars Normal Edit filter | Notifications</span>,
            <span key="b">Break between pushes, here and again under Settings</span>,
          ]),
          why: 'No links on a row, no second matcher of which filters reach the camera, and the camera’s break between pushes in one place only.',
        }}
      />
    </Block>
  );
}

/**
 * The Notifications settings page: HOW notices reach me, beside the
 * Events page's WHAT; the level by channel grid, quiet hours and pause; why push cannot work, in a
 * short line and a callout; a device row with commas and a warning badge.
 */
function NotificationsDeliveryPattern() {
  const [grid, setGrid] = useState<Record<string, boolean>>({});
  const levels = [
    ['Normal', 'Held back in quiet hours and while paused.'],
    ['Important', 'Sent without a sound in quiet hours; held while paused.'],
    ['Critical', 'Always sent, in quiet hours and while paused.'],
  ] as const;
  const bad = (rows: readonly ReactNode[]) => (
    <div className={styles.doDontSpecimen}>
      {rows.map((row, at) => (
        <div key={at} className={styles.doDontSpecimenRow}>
          {row}
        </div>
      ))}
    </div>
  );
  return (
    <Block
      id="notifications-delivery"
      title="Notifications: how notices reach me"
      rule="Preferences › Account › Notifications is HOW (channels for each level, my address, quiet hours, pause, my devices); the Events page is WHAT (filters and their Notify). Every control saves itself; what each level does is in the Channels (i), not a line under each level (patterns/settings.md)."
    >
      <h3 className={styles.sub}>Channels</h3>
      <DoDont
        good={{
          example: (
            <div className={notificationStyles.levelGrid}>
              <div className={notificationStyles.levelRow}>
                <span className={notificationStyles.levelHead}>Level</span>
                <span className={notificationStyles.levelHead}>Push</span>
                <span className={notificationStyles.levelHead}>E-mail</span>
              </div>
              {levels.map(([level]) => (
                <div key={level} className={notificationStyles.levelRow}>
                  <span className={notificationStyles.levelName}>{level}</span>
                  {['push', 'email'].map((channel) => (
                    <span key={channel} className={notificationStyles.levelCell}>
                      <Switch
                        label={`${level} by ${channel}`}
                        hideLabel
                        checked={grid[`${level}.${channel}`] ?? true}
                        onChange={(on) => {
                          setGrid((now) => ({ ...now, [`${level}.${channel}`]: on }));
                        }}
                      />
                    </span>
                  ))}
                </div>
              ))}
            </div>
          ),
          why: 'Urgency maps to channels once, in Settings; a filter that goes another way says so in its words ("Important, custom: E-mail").',
        }}
        bad={{
          example: bad([
            <span key="a">Front door: Important</span>,
            <span key="b">(it sends by e-mail only, and nothing on screen says so)</span>,
          ]),
          why: 'A hidden override: a filter going by other channels than its level\'s row must show it, "Custom for this filter".',
        }}
      />
      <h3 className={styles.sub}>When push cannot work here</h3>
      <DoDont
        good={{
          example: <PushUnavailable state="insecure" onRetry={() => undefined} />,
          why: 'A short line, then the details and the docs in the info callout; every reason alike.',
        }}
        bad={{
          example: bad([
            <span key="a">
              This browser does not trust the server&apos;s address, so it cannot receive push. Open
              Bullseye by an address with a trusted certificate: on a phone, install the
              server&apos;s certificate from the Network settings page first (see the docs: Push
              notifications). A private or incognito window cannot receive push either.
            </span>,
          ]),
          why: 'A wall of text where a short line and a callout would do.',
        }}
      />
      <h3 className={styles.sub}>A device row</h3>
      <DoDont
        good={{
          example: (
            <div className={notificationStyles.deviceText}>
              <span className={notificationStyles.deviceNameLine}>
                <span className={notificationStyles.deviceName}>Safari on iPhone</span>
                <Badge variant="subtle" tone="warning">
                  Not getting through
                </Badge>
              </span>
              <span className={notificationStyles.deviceFacts}>
                Added 31 Oct, last sent 7 Nov 17:54
              </span>
            </div>
          ),
          why: 'The name, a warning badge beside it, and a muted second line joined by commas.',
        }}
        bad={{
          example: bad([
            <span key="a">Safari on iPhone</span>,
            <span key="b">
              {'Added 31/10/2026, 00:21 · Last sent 07/11/2026, 17:54 · Not getting through'}
            </span>,
          ]),
          why: 'Middle dots between facts, and a state hidden in the line.',
        }}
      />
    </Block>
  );
}

/** The owner's design review of the filter list and editor (2026-11-06), each rule as a Do and a Don't. */
function FiltersDoDontPattern() {
  const [order, setOrder] = useState(DS_SPECIMEN_FILTERS);
  const [seconds, setSeconds] = useState<number | null>(30);
  const bad = (rows: readonly ReactNode[]) => (
    <div className={styles.doDontSpecimen}>
      {rows.map((row, at) => (
        <div key={at} className={styles.doDontSpecimenRow}>
          {row}
        </div>
      ))}
    </div>
  );
  return (
    <Block
      id="filters-do-dont"
      title="Filters: Do and Don't"
      rule="Each of the owner's points on the filter list and editor (2026-11-06: 'Design sucks'), the wrong specimen beside the right one (patterns/filters.md)."
    >
      <FilterDoDont
        title="A row's actions"
        why="No '…' on rows: a row opens on a press; pin and hide are in Edit list, delete is in the editor."
        good={bad([
          <span key="a">Front door 46</span>,
          <span key="b">Edit list: ⠿ Front door 📌 👁</span>,
        ])}
        bad={bad([<span key="a">Front door</span>, <span key="b">⋯</span>])}
      />
      <FilterDoDont
        title="What a row says"
        why="No middle-dot meta lines: a quiet badge only when it differs from the default, the count on its own."
        good={bad([<span key="a">🔔 Front door 46</span>])}
        bad={bad([<span key="a">Front door</span>, <span key="b">Normal · Pushes · 0 today</span>])}
      />
      <FilterDoDont
        title="One grouping everywhere"
        why="An unsorted picker: a public filter first, All events not first, the selected one moved to the end, no separators."
        good={<FeedPicker choice="filter:dune" onChoose={() => undefined} lists={DS_LISTS} />}
        bad={bad(DS_UNSORTED.map((name) => <span key={name}>{name}</span>))}
      />
      <FilterDoDont
        title="The phone's feed picker"
        why="A row of outlined pills that scrolls sideways (old-fashioned): All events and Detections beside every saved filter, the chosen one off screen."
        good={
          <div className={styles.feedPickerSpecimen}>
            <FeedPicker choice="detections" onChoose={() => undefined} lists={DS_LISTS} />
            <FeedPicker choice="filter:dune" onChoose={() => undefined} lists={DS_LISTS} />
          </div>
        }
        bad={
          <div className={styles.feedPickerOldRow}>
            {['All events', 'Detections', 'Loitering', 'Walkway', 'Dune'].map((name) => (
              <ToggleChip key={name} pressed={name === 'Dune'} onPress={() => undefined}>
                {name}
              </ToggleChip>
            ))}
          </div>
        }
      />
      <FilterDoDont
        title="Notify me with no device"
        why="Notify me is on, no device of mine gets push, and nothing says so: the phone never rings and no one knows why."
        good={
          <div className={styles.doDontSpecimen}>
            <SwitchRow label="Notify me" checked onChange={() => undefined} />
            <NoDeviceHint lack={{ reaching: [], over: false }} />
          </div>
        }
        bad={
          <div className={styles.doDontSpecimen}>
            <SwitchRow label="Notify me" checked onChange={() => undefined} />
          </div>
        }
      />
      <FilterDoDont
        title="Notify me with no device, e-mail set up"
        why="A warning that nothing comes, though e-mail does."
        good={
          <div className={styles.doDontSpecimen}>
            <SwitchRow label="Notify me" checked onChange={() => undefined} />
            <NoDeviceHint lack={{ reaching: ['email'], over: false }} />
          </div>
        }
        bad={
          <div className={styles.doDontSpecimen}>
            <SwitchRow label="Notify me" checked onChange={() => undefined} />
            <NoDeviceHint lack={{ reaching: [], over: false }} />
          </div>
        }
      />
      <FilterDoDont
        title="Leaving a filter with changes"
        why="The way to the place a line leads to costs the filter: nothing on it saves."
        good={bad([
          <span key="a">Keep editing</span>,
          <span key="b">Discard changes</span>,
          <strong key="c">Save and continue</strong>,
        ])}
        bad={bad([<span key="a">Keep editing</span>, <strong key="b">Discard changes</strong>])}
      />
      <FilterDoDont
        title="A one-camera feed"
        why="Every saved filter offered beside one camera: the remembered Dune stays chosen, and Pantry's feed is empty."
        good={
          <FeedPicker
            choice="detections"
            onChoose={() => undefined}
            lists={DS_CAMERA_LISTS}
            cameraId="pantry"
          />
        }
        bad={bad(DS_CAMERA_BAD.map((name) => <span key={name}>{name}</span>))}
      />
      <FilterDoDont
        title="Order"
        why="Reorder by dragging a handle, not Move up / Move down in a menu."
        good={
          <SortableList
            label="Specimen filters"
            items={order}
            keyOf={(one) => one}
            nameOf={(one) => one}
            render={(one) => <span>{one}</span>}
            onMove={setOrder}
          />
        }
        bad={bad([<span key="a">Front door</span>, <span key="b">Move up · Move down</span>])}
      />
      <FilterDoDont
        title="A list of ticks"
        why="Every list of checkboxes has All and None, and says Any or Any of these."
        good={bad([<span key="a">Objects: Any of these</span>, <span key="b">All, None</span>])}
        bad={bad([<span key="a">Objects</span>, <span key="b">☐ Person ☐ Vehicle ☐ Animal</span>])}
      />
      <FilterDoDont
        title="A duration"
        why="A time is the duration field (sec, min, hours), never a bare seconds input."
        good={
          <DurationField
            label="Stays at least"
            min={1}
            max={600}
            seconds={seconds}
            onChange={setSeconds}
          />
        }
        bad={bad([<span key="a">For at least</span>, <span key="b">[ 30 ] s</span>])}
      />
      <FilterDoDont
        title="The preview"
        why="A long sentence with no pictures; the count as the editor's headline over everything."
        good={bad([
          <span key="a">Would have matched 46 times in the last 24 h. See the matches</span>,
          <span key="b">(its panel: ▣ ▣ ▣)</span>,
        ])}
        bad={bad([<span key="a">This rule would have matched 46 times in the last 24 h</span>])}
      />
      <FilterDoDont
        title="Words"
        why="Plain words: Schedule, Objects, Event types, Only / All except, Show events that…"
        good={bad([<span key="a">Schedule, Objects, Event types, Only / All except</span>])}
        bad={bad([<span key="a">Hours, Labels, Kinds, Only these / Leave out, Matches</span>])}
      />
      <FilterDoDont
        title="Event types"
        why="No grey bullet dots: every kind has a pictogram, a generic one where none fits."
        good={bad([
          <span key="a">
            <KindGlyphSlot source="onvif_profile_t" kind="vendor.Something" /> A vendor kind
          </span>,
        ])}
        bad={bad([<span key="a">• A vendor kind</span>])}
      />
      <FilterDoDont
        title="Room to edit"
        why="Squeezed into the narrow left column: the switch cut off, every line wrapped."
        good={bad([
          <span key="a">Middle column: the editor, its parts in two columns</span>,
          <span key="b">Left: the list, the row marked Editing</span>,
        ])}
        bad={bad([<span key="a">Left column: Whole picture | Only i…</span>])}
      />
      <FilterDoDont
        title="Zones by name"
        why="A zone's id on screen ('Zones: zone-gate') says nothing."
        good={bad([<span key="a">Zones: Dune on Dune</span>])}
        bad={bad([<span key="a">Zones: zone-gate</span>])}
      />
      <FilterDoDont
        title="A picture's own words"
        why="Words drawn in the picture's corner under the card's kind chip read as stray text ('Person 14Z')."
        good={bad([<span key="a">[Gate 12:04:05Z] … picture … [Person]</span>])}
        bad={bad([<span key="a">[Person]14Z</span>])}
      />
      <FilterDoDont
        title="A drop the list refuses"
        why="A row that snaps back unexplained looks broken."
        good={bad([<span key="a">Dashed in the danger colour: 'Pinned filters stay first'</span>])}
        bad={bad([<span key="a">The row jumps back after the drop</span>])}
      />
      <FilterDoDont
        title="A row on one line"
        why="The count dropped to its own line, a badge and '0' on a second, 'Hide the conditions' and 'Editing' under the row."
        good={bad([
          <span key="a">🔔 Front door 46</span>,
          <span key="b">👥 Gate ✎ (hovered or selected)</span>,
        ])}
        bad={bad([
          <span key="a">Objects any…</span>,
          <span key="b">Keeps footage 0 / Hide the conditions / Editing</span>,
        ])}
      />
      <FilterDoDont
        title="Search while editing"
        why="Two camera lists on screen at once is confusing."
        good={bad([<span key="a">The list, then + New filter; the search put away</span>])}
        bad={bad([<span key="a">The editor's Cameras and the search's Cameras side by side</span>])}
      />
      <FilterDoDont
        title="Icons over a row's end"
        why="The pencil, pin and hide laid over half a badge: 'Keeps f…'."
        good={bad([
          <span key="a">👥 Gate 51</span>,
          <span key="b">👥 Gate ✎ (the pencil in the count's place)</span>,
        ])}
        bad={bad([<span key="a">Gate 👥 Keeps f✎ 📌 ⊘</span>])}
      />
      <FilterDoDont
        title="No middle-dot separators"
        why="A middle dot between facts says nothing about how they relate."
        good={bad([
          <span key="a">Person, Bullseye detections</span>,
          <span key="b">Cameras: Gate, whole picture</span>,
        ])}
        bad={bad([
          <span key="a">Person · Bullseye detections</span>,
          <span key="b">Why is this here? Gate: Gate · person · its zone</span>,
        ])}
      />
      <h3 className={styles.sub}>Bullseye or server, never the box</h3>
      <DoDont
        good={{
          example: bad([
            <span key="a">Can&rsquo;t reach Bullseye</span>,
            <span key="b">Speed on this server</span>,
          ]),
          why: 'Bullseye when it acts or answers, server for the hardware; a drawn box (a detection’s box, a checkbox) keeps its word.',
        }}
        bad={{
          example: bad([
            <span key="a">Can&rsquo;t reach the box</span>,
            <span key="b">Speed on this box</span>,
          ]),
          why: 'Don’t call the device “the box”: jargon a camera owner never chose.',
        }}
      />
      <FilterDoDont
        title="A squeezed name"
        why="The name cut to a few letters so its badges and count keep one line: 'Obj ec…'."
        good={bad([
          <span key="a">👥 Objects anywhere 51</span>,
          <span key="b">Camera events ticke… 51</span>,
        ])}
        bad={bad([<span key="a">Obj ec… 👥 Keeps footage 51</span>])}
      />
      <FilterDoDont
        title="One page"
        why="A short form split into rows that each open a panel with Back and Done, and a Save of its own inside Notify me ('This UI is ugly')."
        good={bad([
          <span key="a">Where: [ Cameras: tree, a quiet choice per camera ]</span>,
          <span key="b">
            What: [ Objects: chips, one switch ] [ Sources: Only | All except, Remove ]
          </span>,
          <span key="c">Then: [ Notify me ◉ / Urgency, At most once every, Pause ] Save</span>,
        ])}
        bad={bad([
          <span key="a">Cameras Gate, whole picture › | Objects Person › | Notify me ◉ ›</span>,
          <span key="b">← Notify me [Done] … [Save]</span>,
        ])}
      />
      <FilterDoDont
        title="Delete, asked first"
        why="A confirmation that closes at once and leaves the link idle while Bullseye still works: no sign it is deleting, and a refusal lands nowhere."
        good={
          <ConfirmAction
            label="Delete filter"
            title="Delete Gate?"
            confirmLabel="Delete"
            destructive
            onConfirm={() => new Promise((done) => setTimeout(done, 800))}
          >
            The filter goes, with its subscriptions and rules. The events stay.
          </ConfirmAction>
        }
        bad={bad([
          <span key="a">[Delete] pressed: the dialog gone, nothing busy, a red line later</span>,
        ])}
      />
      <FilterDoDont
        title="Remove, off while in use"
        why="Remove enabled on a model a module uses: a smart search tower goes and the module falls back to another model with no word of a re-index (2026-11-22)."
        good={
          <ConfirmAction
            label="Remove"
            title="Remove siglip2-b16-224-text?"
            confirmLabel="Remove"
            destructive
            disabled
            disabledReason="In use by Smart search. Choose another model first."
            onConfirm={() => Promise.resolve()}
          >
            Its file is deleted from this server. You can install it again later.
          </ConfirmAction>
        }
        bad={bad([<span key="a">siglip2-b16-224-text, In use: [Remove] enabled</span>])}
      />
      <FilterDoDont
        title="A duration in a row"
        why="The field's own label over it repeats the row's label beside it; an empty field's meaning cut short."
        good={
          <SettingRow
            kind="choice"
            summary={formatDuration(30)}
            label="Stays at least"
            labelFor="group"
          >
            <DurationField
              label="Stays at least"
              hideLabel
              min={1}
              max={600}
              seconds={30}
              onChange={() => undefined}
            />
          </SettingRow>
        }
        bad={bad([<span key="a">Stays at least / Stays at least [ The came ] min</span>])}
      />
      <FilterDoDont
        title="A module's length of time"
        why="A module's field spec drew a length of time as a number with a fixed unit: 300 s where the core's own rows say 5 min, and an hour typed as 3600."
        good={
          <SettingRow
            kind="choice"
            summary={formatDuration(300)}
            label="Describe the whole picture every"
            labelFor="group"
          >
            <DurationField
              label="Describe the whole picture every"
              hideLabel
              min={0}
              max={3600}
              seconds={300}
              onChange={() => undefined}
            />
          </SettingRow>
        }
        bad={bad([<span key="a">Describe the whole picture every [ 300 ] s</span>])}
      />
      <FilterDoDont
        title="A length counted in days"
        why="How long a sign-in lasts is weeks, so sec, min and hours made 30 days read as 720 hours. A length counted in days offers hours and days (units={LONG_DURATION_UNITS}); every other length keeps sec, min and hours."
        good={
          <SettingRow
            kind="choice"
            summary={formatDuration(2_592_000, LONG_DURATION_UNITS)}
            label="Sign out after inactivity"
            labelFor="group"
          >
            <DurationField
              label="Sign out after inactivity"
              hideLabel
              min={3600}
              max={31_536_000}
              seconds={2_592_000}
              units={LONG_DURATION_UNITS}
              onChange={() => undefined}
            />
          </SettingRow>
        }
        bad={bad([<span key="a">Sign out after inactivity [ 720 ] hours</span>])}
      />
      <FilterDoDont
        title="One segmented look"
        why="Two looks side by side: Only | All except a raised pill in a track, Everyone | Chosen people an outlined box with dividers. SegmentedControl has one look, no variant."
        good={
          <SegmentedControl
            label="Who"
            options={[
              { value: 'everyone', label: 'Everyone' },
              { value: 'chosen', label: 'Chosen people' },
            ]}
            value="chosen"
            onChange={() => undefined}
          />
        }
        bad={bad([
          <span key="a">[ Everyone | Chosen people ] in a bordered box beside a track</span>,
        ])}
      />
      <FilterDoDont
        title="Who sees it"
        why="A form field's select set vertically between the name and the preview's line: it reads as a field of the form, not a property of the filter."
        good={
          <Select
            label="Who sees it"
            hideLabel
            variant="quiet"
            leadingIcon={Users}
            options={[
              { value: 'public', label: 'Everyone' },
              { value: 'private', label: 'Only me' },
            ]}
          />
        }
        bad={bad([
          <span key="a">Gate [ Everyone ▾ ], centred between the name and the line under it</span>,
        ])}
      />{' '}
      <FilterDoDont
        title="Plain sentences"
        why="Semicolon chains and system words nobody says: 'Gate: Gate; person; its zone', 'Edited elsewhere, shown as a condition'."
        good={bad([
          <span key="a">You were notified by Gate (revision 3), push.</span>,
          <span key="b">Matches Gate: camera Gate, person, in its zone.</span>,
        ])}
        bad={bad([
          <span key="a">Why is this here? Gate: Gate; person; its zone</span>,
          <span key="b">
            Zones: Gate on Gate. Edited elsewhere, shown as a condition: kept as it is.
          </span>,
        ])}
      />
      <FilterDoDont
        title="Why is this here?"
        why="Bare paragraphs, one under another ('Camera Dune: yes.'), a sentence of the filter that cannot say what did not match, and 'Working it out…' while it loads (the approved panel)."
        good={
          <div className={styles.doDontSpecimen}>
            <FactList label="Conditions, a specimen">
              <FactRow icon={Check} tone="success" mark="Matched" label="Camera" value="Dune" />
              <FactRow
                icon={Check}
                tone="success"
                mark="Matched"
                label="Person, vehicle or animal"
                value="89%"
              />
              <FactRow
                icon={Clock}
                tone="muted"
                mark="Counted at the time"
                label="Moving"
                value="Counted at the time"
              />
              <FactRow
                icon={BellOff}
                tone="muted"
                mark="No notice"
                label="Push to you"
                value="Not sent: paused"
              />
              <FactRow
                icon={Save}
                tone="neutral"
                mark="Footage"
                label="Footage"
                value="Kept as event footage"
              />
            </FactList>
          </div>
        }
        bad={bad([
          <span key="a">Camera Dune: yes.</span>,
          <span key="b">Push to you by Dune (revision 3) was not sent (skipped).</span>,
          <span key="c">Working it out…</span>,
        ])}
      />
      <FilterDoDont
        title="What happened says why"
        why="'No_channel to inna', 'FootageKept' (a value that says nothing) and 'Not sent: held back' with no reason: a code on screen, and a hold that does not say what held it. The numbers are the ones Bullseye stored with the notice."
        good={
          <div className={styles.doDontSpecimen}>
            <FactList label="What happened, a specimen">
              <FactRow
                icon={BellOff}
                tone="muted"
                mark="No notice"
                label="Push to you"
                value="Not sent: a push about this camera went 3 min ago (break between pushes)"
              />
              <FactRow
                icon={BellOff}
                tone="muted"
                mark="No notice"
                label="inna"
                value="Not sent: no way to reach them (no phone or e-mail set up)"
              />
            </FactList>
          </div>
        }
        bad={bad([
          <span key="a">No_channel to inna: Not sent</span>,
          <span key="b">Push to you: Not sent: held back</span>,
          <span key="c">FootageKept</span>,
        ])}
      />
      <FilterDoDont
        title="Loading lives on the control"
        why="'Loading…' under the player's picture each time the event, the quality or the position changed."
        good={
          <span className={styles.doDontSpecimen}>
            <span className={styles.doDontSpecimenRow}>
              <PictureBusySpecimen />
              <span>The last frame stays, the spinner over it.</span>
            </span>
            <Collapsible variant="link" title="Why is this here?" open waiting>
              {null}
            </Collapsible>
          </span>
        }
        bad={bad([<span key="a">[ the picture ]</span>, <span key="b">Loading…</span>])}
      />
      <FilterDoDont
        title="A waiting button keeps its words"
        why="The button's words swapped for what it is doing ('Exporting…', 'Applying…', 'Loading more events…'): the button changes width and says a wait in words."
        good={
          <span className={styles.doDontSpecimen}>
            <span className={styles.doDontSpecimenRow}>
              <Button busy>Load more</Button>
              <span>Past the delay, its spinner over its own words.</span>
            </span>
          </span>
        }
        bad={bad([<span key="a">[ Exporting… ]</span>])}
      />
      <FilterDoDont
        title="Days are direct in the time menu"
        why="Days were behind 'Custom…' at the end of the Time list, in a modal; the owner did not find them."
        good={bad([
          <span key="a">[ 5 to 10 Nov ▾ ]</span>,
          <span key="b">Days: [ From 5 Nov | To 10 Nov ], the calendar, times optional</span>,
          <span key="c">Quick ranges: [ Last 24 hours ▾ ]</span>,
        ])}
        bad={bad([<span key="a">[ Last 24 hours ▾ ] … Custom…</span>])}
      />
      <FilterDoDont
        title="A range keeps the keyboard in the calendar"
        why="Picking the first day remounted the calendar and the focus fell to the page; the days were the browser's, not the server's (review, 2026-11-10)."
        good={bad([
          <span key="a">Pick the first day: 5 Nov, then the focus is on the last day</span>,
          <span key="b">6 to 9 Nov marked as in the range, the server's days</span>,
        ])}
        bad={bad([<span key="a">Pick 5 Nov, and the focus is lost</span>])}
      />
      <FilterDoDont
        title="More results by Load more, never a cap"
        why="Search stopped at 500 with 'Showing the first 500 results. Narrow the time range or filters to see more.' (Load more instead)."
        good={
          <span className={styles.doDontSpecimen}>
            <span className={styles.doDontSpecimenRow}>
              <Button>Load more</Button>
              <span>Under the results, every page by the cursor, as in Logs.</span>
            </span>
          </span>
        }
        bad={bad([<span key="a">Showing the first 500 results. Narrow the time range.</span>])}
      />
      <FilterDoDont
        title="Hours of every day say so in a chip"
        why="A time-of-day window that only the time menu shows: the results look cut short with no reason on screen."
        good={bad([
          <span key="a">[ 5 to 10 Nov ▾ ]</span>,
          <span key="b">( Every day, 20:00 to 02:30 × )</span>,
        ])}
        bad={bad([<span key="a">[ 5 to 10 Nov ▾ ] and no chip</span>])}
      />
      <FilterDoDont
        title="Highlights apart"
        why="The selected row and a hovered neighbour merged into one block."
        good={bad([
          <span key="a">[ Gate ] (selected)</span>,
          <span key="b">[ Objects anywhere ] (hovered, 2 px apart)</span>,
        ])}
        bad={bad([
          <span key="a">[ Gate</span>,
          <span key="b">Objects anywhere ] (one block)</span>,
        ])}
      />
      <FilterDoDont
        title="Edit list"
        why="Grips, pin and hide on every row at rest crowd the list ('cluttered, needs elegance')."
        good={bad([
          <span key="a">Filters ⇅</span>,
          <span key="b">Edit list: ⠿ Gate 📌 👁, Done</span>,
        ])}
        bad={bad([
          <span key="a">⠿ Gate 📌 👁 ✎ 51</span>,
          <span key="b">⠿ Objects anywhere 📌 👁 ✎ 51</span>,
        ])}
      />
      <FilterDoDont
        title="The column while editing"
        why="The rows ran to the column's edge, the selected one bleeding into the middle column, once the editor opened."
        good={bad([<span key="a">The same column, width and inset, editing or not</span>])}
        bad={bad([<span key="a">A selected row past the column's edge</span>])}
      />
      <FilterDoDont
        title="AND"
        why="AND trailed some lists and led others."
        good={bad([<span key="a">──── AND ────</span>])}
        bad={bad([<span key="a">Animal</span>, <span key="b">AND (under the list)</span>])}
      />
      <FilterDoDont
        title="Rules"
        why="A switch, 'On.', a segmented control and 'Remove the rule' for one choice."
        good={bad([
          <span key="a">
            Urgency: Normal | Important | Critical, Keep footage ◉, Turn off for everyone…
          </span>,
        ])}
        bad={bad([<span key="a">◉ Priority · On. · Normal | Urgent · Remove the rule</span>])}
      />
      <FilterDoDont
        title="Urgency"
        why="Two near-synonyms side by side (Priority on the filter, Urgency on each subscription), and a level that said nothing of where it goes."
        good={bad([
          <span key="a">Urgency: Normal | Important | Critical</span>,
          <span key="b">Critical: Push, E-mail, even in quiet hours and a pause</span>,
        ])}
        bad={bad([
          <span key="a">Priority: Normal | Urgent</span>,
          <span key="b">Urgency: Normal | Important | Critical (per subscription)</span>,
        ])}
      />
      <FilterDoDont
        title="Least confidence"
        why="A number field whose placeholder is cut to 'Camera's', and 'The camera's | Own', did not say what it is."
        good={
          <Select
            label="Least confidence"
            options={[
              { value: '', label: "Camera's default" },
              { value: '60', label: '60%' },
              { value: '70', label: '70%' },
            ]}
          />
        }
        bad={bad([<span key="a">Least confidence [Camera'|] %</span>])}
      />
      <FilterDoDont
        title="Moving"
        why="'Moving in a zone' as a condition with a zone list of its own, every camera's zones in it: zones chosen in two places."
        good={bad([<span key="a">Where: Gate, Dune. What: Only moving objects ◉</span>])}
        bad={bad([<span key="a">Moving in a zone: ☐ Dune ☐ Path ☐ Street (Yard's)</span>])}
      />
      <FilterDoDont
        title="Actions and preview"
        why="A line over the foot, 'No changes', and a red Delete at rest ('could be more polished')."
        good={bad([
          <span key="a">At rest: 🗑 Delete filter … ⧉ Save as copy [Save] (off)</span>,
          <span key="b">After an edit: 🗑 Delete filter … ⧉ Save as copy [Discard] [Save]</span>,
        ])}
        bad={bad([<span key="a">──── Delete (red) … No changes [Save as copy] [Save]</span>])}
      />
      <FilterDoDont
        title="Save states on the button"
        why="A status line that shifts the layout: 'Not saved: the results show the filter as saved.'."
        good={
          <span className={styles.doDontSpecimen}>
            <Button variant="primary" disabled>
              Save
            </Button>{' '}
            <Button variant="primary" busy>
              Save
            </Button>
          </span>
        }
        bad={bad([
          <span key="a">Not saved: the results show the filter as saved.</span>,
          <span key="b">[Save]</span>,
        ])}
      />
      <FilterDoDont
        title="A settings page's Save is always there"
        why="The bar came with the first edit and said '1 unsaved change' (no text that shifts the layout)."
        good={bad([
          <span key="a">At rest: [Save] (off)</span>,
          <span key="b">After an edit: [Save] Discard</span>,
        ])}
        bad={bad([<span key="a">1 unsaved change Discard [Save]</span>])}
      />
      <FilterDoDont
        title="A control that saves on its own and fails"
        why="'The change could not be saved.' as a line in View options."
        good={
          <span className={styles.doDontSpecimen}>
            <Switch
              label="Seamless tiles"
              checked={false}
              onChange={() => undefined}
              saveFailure={{ reason: 'Bullseye is busy.', onEnd: () => undefined }}
            />
          </span>
        }
        bad={bad([
          <span key="a">Seamless tiles ◯</span>,
          <span key="b">The change could not be saved.</span>,
        ])}
      />
      <FilterDoDont
        title="No toast for a save that took"
        why="'Settings saved / The recorder uses them from now on.' after every save: Save's state already says it."
        good={bad([<span key="a">[Save] (off again) Discard gone</span>])}
        bad={bad([
          <span key="a">✓ Settings saved</span>,
          <span key="b">The recorder uses them from now on.</span>,
        ])}
      />
      <FilterDoDont
        title="Counts say their window"
        why="'Today' when the server counts the last 24 h."
        good={bad([<span key="a">46 in the last 24 h</span>])}
        bad={bad([<span key="a">46 today</span>])}
      />
      <FilterDoDont
        title="Where"
        why="'Zones is not intuitive, it should be incorporated to cameras': each camera its whole picture or some zones."
        good={bad([
          <span key="a">☑ Fence — Whole picture</span>,
          <span key="b">☑ Dune — In zones: ☑ Dune</span>,
        ])}
        bad={bad([
          <span key="a">Cameras: ☑ Fence ☑ Dune</span>,
          <span key="b">Zones: ☑ Dune</span>,
        ])}
      />
      <FilterDoDont
        title="No locked built-in among my filters"
        why="'Either it can be deleted or it's a fixed system item': a built-in rule in the list, 'Kept as it is: Counted by the camera events rule', and a Delete link that answers with a red line."
        good={bad([
          <span key="a">
            Camera alarms: Sources Camera alarms, Camera analytics; Event types Tamper, Person…
          </span>,
          <span key="b">🗑 Delete filter (an administrator's), Save as copy, Save</span>,
        ])}
        bad={bad([
          <span key="a">
            Camera events ticked Alert: Kept as it is: Counted by the camera events rule
          </span>,
          <span key="b">
            A built-in filter cannot be changed or deleted (in red), 🗑 Delete filter
          </span>,
        ])}
      />
    </Block>
  );
}
