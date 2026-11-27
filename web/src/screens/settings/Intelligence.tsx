import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Camera, ScanEye } from 'lucide-react';
import { useApi } from '../../api/context';
import type { Device, IntelligenceStatus, SettingData } from '../../api/types';
import { EmptyState } from '../../components/EmptyState';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { NumberField } from '../../components/NumberField';
import { CompactRows, SettingGroup, SettingNote } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { Switch } from '../../components/Switch';
import { Table, type TableColumn } from '../../components/Table';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { formatBytes } from '../dashboardFacts';
import { describeError } from '../errors';
import { cameraHref } from './CamerasSection';
import {
  DETECTION_LABELS,
  DETECTION_PATHS,
  WeakDetectionRows,
  DetectionRows,
  useDetectionGroupDrawn,
  MODEL_PATH,
  RATE_INFO,
  useWake,
  WAKE_VALUES,
} from './DetectionSettings';
import {
  AloneOrSomeCell,
  AloneOrSomeSetting,
  caption,
  choiceText,
  current,
  NumberSetting,
  OnOffSetting,
  parseNumber,
  SettingCell,
} from './fields';
import styles from './intelligence.module.css';
import settingStyles from './settings.module.css';
import { cameraContributedPaths } from '../../modules/contributions';
import { DETECTION, useDetectionShown } from '../../modules/detection/detection';
import { ModuleSettings } from '../../modules/ModuleSettings';
import { modulesOn, useModules } from '../../modules/useModules';
import { CameraScopesProvider, LayersSaveBar, useCameraScope } from './cameraScopes';
import { ModuleTab } from './ModuleTab';
import { ModelLibrarySection } from './ModelLibrary';
import { BacklogCard, BudgetCard, useTier2 } from './ModulesBudget';
import { ReindexCard } from './Reindex';
import { usePermissions } from '../../api/permissions';
import { SectionForm } from './SectionForm';
import {
  intelligenceTabHref,
  intelligenceTabPaths,
  type IntelligenceTabId,
} from './intelligenceTabs';
import { navigate } from '../../navigation';
import { TabPanel } from '../../components/Tabs';
import { moduleSwitches, settingPlaces } from './sectionPaths';
import type { SettingsScope } from './useSettingsScope';

/** How often the page reads the AI host's status while it is shown. */
export const INTELLIGENCE_POLL_MS = 5000;

/** A camera that sheds more than this share of the frames due for detection is advised to use its own motion events. */
export const SHED_ADVICE_SHARE = 0.1;

type CameraStatus = IntelligenceStatus['cameras'][number];

/** The settings a camera's row on this page edits; the page's Save bar saves them. */
type RowPath = 'detection.enabled' | 'detection.rate_fps' | 'detection.wake';

/** A wake value as a list of strings in the choices' order, whatever order it was stored in. */
export const wakeOf = (value: unknown): string[] => {
  const values = Array.isArray(value) ? value.map(String) : [];
  return WAKE_VALUES.filter((one) => values.includes(one));
};

/**
 * "Woken by" in a table cell: the value in words on a field that opens the settings row's own
 * control in a popover, Always or "When woken by" and the sources ticked under it (owner,
 * 2026-11-09; the checkbox list of 2026-11-02 is the sources' boxes).
 */
function WakeCell({ row }: { row: CellRow }) {
  const wake = useWake();
  return (
    <CameraSettingCell
      camera={row.status.camera}
      name={row.name}
      path="detection.wake"
      label={DETECTION_LABELS['detection.wake']}
      format={wake.words}
    >
      {(scope, named, describedBy) => {
        const value = current(scope, 'detection.wake');
        return (
          <AloneOrSomeCell
            shape={wake.shape}
            label={named}
            value={value}
            shown={wake.short(value)}
            words={wake.words(value)}
            invalid={scope.errors['detection.wake'] !== undefined}
            describedBy={describedBy}
            onChange={(wire) => {
              scope.setDraft('detection.wake', { wire, complete: true });
            }}
          />
        );
      }}
    </CameraSettingCell>
  );
}

/** The (i) of the Woken by column, in the catalog's words. */
function WakeInfo() {
  return <>{useWake().info}</>;
}

/** What the "use the camera's own events" suggestion sets: camera events in place of motion or always, sound kept. */
export function cameraEventsWake(wake: readonly string[]): string[] {
  return wake.includes('sound') ? ['camera_events', 'sound'] : ['camera_events'];
}

const DEVICE_WORDS: Readonly<Record<NonNullable<IntelligenceStatus['device']>, string>> = {
  'openvino-gpu': 'Intel GPU (OpenVINO)',
  'openvino-cpu': 'CPU (OpenVINO)',
  cpu: 'CPU',
  fake: 'Test detector (no model)',
};

export const NOT_MEASURED = 'Not measured yet';
export const NOT_REPORTED = 'Not reported by this system';

/**
 * The share of the frames due for detection in the last hour that were shed. The AI host reports
 * the frames shed, not the frames due: the due ones are taken as the rate in force for the whole
 * hour, the most it could have been asked to look at, so the share is never overstated.
 */
export function shedShare(camera: CameraStatus): number | null {
  if (camera.shedFramesHour === null || camera.rateInForce === null || camera.rateInForce <= 0) {
    return null;
  }
  return camera.shedFramesHour / (camera.rateInForce * 3600);
}

/**
 * Whether the page suggests the camera's own motion events: it sheds over a tenth, and the box
 * decodes it all the time (its own motion or Always wakes the detector).
 */
export function suggestsCameraMotion(camera: CameraStatus, wake: readonly string[]): boolean {
  const share = shedShare(camera);
  return (
    share !== null &&
    share > SHED_ADVICE_SHARE &&
    (wake.includes('motion') || wake.includes('always'))
  );
}

// ---------- A setting in a table cell ----------

interface CellRow {
  status: CameraStatus;
  name: string;
}

/**
 * One setting of a camera in the table: `SettingCell` with the camera's layer, its name in the
 * control's label ("Detection on Gate") and in the reset ("Use the global value for …").
 */
function CameraSettingCell({
  camera,
  name,
  path,
  label,
  format,
  children,
}: {
  camera: string;
  name: string;
  path: RowPath;
  label: string;
  format?: (value: SettingData | null) => string;
  children: (scope: SettingsScope, named: string, describedBy: string) => ReactNode;
}) {
  const scope = useCameraScope(camera);
  if (scope?.settings === null && scope.notice?.kind === 'failure') {
    return (
      <span className={styles.muted} title={scope.notice.text}>
        <span aria-hidden="true">–</span>
        <span className="sr-only">This camera's settings cannot be read: {scope.notice.text}</span>
      </span>
    );
  }
  if (!scope?.settings || !scope.stored(path)) {
    return <span className={styles.muted}>…</span>;
  }
  const named = `${label} on ${name}`;
  const describedBy = `intelligence-${camera}-${path}`.replace(/[^A-Za-z0-9_-]/g, '-');
  return (
    <SettingCell
      shown={caption(scope, 'camera', path, named, format)}
      describedBy={describedBy}
      error={scope.errors[path]}
      path={path}
    >
      {children(scope, named, describedBy)}
    </SettingCell>
  );
}

const ms = (value: number | null) => (value === null ? null : `${value.toFixed(1)} ms`);

const fps = (value: number | null) => (value === null ? null : `${String(value)} fps`);

/**
 * "120 frames", "1 frame": what the shed figure counts. A count, never a share: the AI host does
 * not report the frames due, so a percent would only be a lower bound.
 */
const frames = (value: number | null) =>
  value === null ? null : `${String(value)} ${value === 1 ? 'frame' : 'frames'}`;

/**
 * "4.2 ms at 5 fps": what a frame costs to decode, and how many are decoded a second. The cell
 * shows the cost alone ("4.2 ms", or the rate when no cost is measured); this is its title.
 */
function decodeText(camera: CameraStatus): string | null {
  const cost = ms(camera.decodeMsPerFrame);
  const rate = fps(camera.decodedFps);
  if (cost === null) return rate;
  return rate === null ? cost : `${cost} at ${rate}`;
}

/** A figure, or a dash read out as "Not measured yet". */
function Figure({ text }: { text: string | null }) {
  return text === null ? (
    <>
      <span aria-hidden="true">–</span>
      <span className="sr-only">{NOT_MEASURED}</span>
    </>
  ) : (
    <>{text}</>
  );
}

/** The AI host's words for a camera's feed, as a person reads them. */
const FEED_WORDS: Readonly<Record<string, string>> = {
  open: 'Receiving',
  sub: 'Sub stream',
  waiting: 'Waiting for the stream',
  starting: 'Starting',
  off: 'Detection off',
  'decoder failed': 'Decoder failed',
};

/** "ended: <reason>", "refused: <reason>", "open; last decode error: <error>" in plain words. */
export function feedWords(feed: string): string {
  const [state = '', error] = feed.split('; last decode error: ');
  const known = FEED_WORDS[state];
  const reasoned = /^(ended|refused): (.*)$/s.exec(state);
  const words = known
    ? known
    : reasoned
      ? `${reasoned[1] === 'ended' ? 'Stream ended' : 'Refused'}: ${reasoned[2] ?? ''}`
      : state.charAt(0).toUpperCase() + state.slice(1);
  return error === undefined ? words : `${words}; last decode error: ${error}`;
}

const feedText = (camera: CameraStatus) =>
  [
    camera.feed === null
      ? camera.enabled
        ? 'Not analysed now'
        : 'Detection off'
      : feedWords(camera.feed),
    camera.ptzAway ? 'away from home' : null,
  ]
    .filter(Boolean)
    .join(', ');

type FeedWord =
  | 'receiving'
  | 'away'
  | 'off'
  | 'idle'
  | 'subStream'
  | 'waiting'
  | 'starting'
  | 'failed'
  | 'ended'
  | 'refused'
  | 'error';

const FEED_SHORT: Readonly<Record<string, FeedWord>> = {
  open: 'receiving',
  sub: 'subStream',
  waiting: 'waiting',
  starting: 'starting',
  off: 'off',
  'decoder failed': 'failed',
};

/**
 * The feed in one short word (the core catalog's `detectionFeed`), so a table row keeps its
 * height: away from home first (it is why the zones pause), a decode error
 * next. An unknown state is null, said in its own words.
 */
export function feedShort(camera: CameraStatus): FeedWord | null {
  if (camera.ptzAway) return 'away';
  if (camera.feed === null) return camera.enabled ? 'idle' : 'off';
  const [state = '', error] = camera.feed.split('; last decode error: ');
  if (error !== undefined) return 'error';
  if (state.startsWith('ended: ')) return 'ended';
  if (state.startsWith('refused: ')) return 'refused';
  return FEED_SHORT[state] ?? null;
}

/** The Feed cell: one short word on one line, the whole state in its title and read out. */
function FeedCell({ camera }: { camera: CameraStatus }) {
  const { t } = useTranslation('core');
  const full = feedText(camera);
  const word = feedShort(camera);
  const words: Readonly<Record<FeedWord, string>> = {
    receiving: t('detectionFeed.receiving'),
    away: t('detectionFeed.away'),
    off: t('detectionFeed.off'),
    idle: t('detectionFeed.idle'),
    subStream: t('detectionFeed.subStream'),
    waiting: t('detectionFeed.waiting'),
    starting: t('detectionFeed.starting'),
    failed: t('detectionFeed.failed'),
    ended: t('detectionFeed.ended'),
    refused: t('detectionFeed.refused'),
    error: t('detectionFeed.error'),
  };
  return (
    <span title={full}>
      <span aria-hidden="true">{word === null ? full : words[word]}</span>
      <span className="sr-only">{full}</span>
    </span>
  );
}

const COLUMNS: readonly TableColumn<CellRow>[] = [
  { key: 'name', header: 'Camera', minWidth: 64, render: (row) => row.name },
  {
    key: 'enabled',
    header: 'Detection',
    // The mark, the switch and the reset, and its header's word: no more.
    width: 86,
    render: (row) => (
      <CameraSettingCell
        camera={row.status.camera}
        name={row.name}
        path="detection.enabled"
        label="Detection"
      >
        {(scope, named, describedBy) => (
          <Switch
            label={named}
            hideLabel
            checked={current(scope, 'detection.enabled') === true}
            invalid={scope.errors['detection.enabled'] !== undefined}
            describedBy={describedBy}
            onChange={(next) => {
              scope.setDraft('detection.enabled', { wire: next, complete: true });
            }}
          />
        )}
      </CameraSettingCell>
    ),
  },
  {
    key: 'rate',
    header: 'Rate cap',
    info: RATE_INFO,
    // The mark, the number field and the reset clear of its steppers: no more, so Woken by has the rest.
    width: 128,
    render: (row) => (
      <CameraSettingCell
        camera={row.status.camera}
        name={row.name}
        path="detection.rate_fps"
        label="Frames a second"
        format={(value) => `${choiceText(value)} fps`}
      >
        {(scope, named, describedBy) => {
          const edit = scope.draft['detection.rate_fps'];
          const stored = current(scope, 'detection.rate_fps');
          return (
            <NumberField
              label={named}
              hideLabel
              unit="fps"
              min={1}
              max={10}
              value={edit?.text ?? (typeof stored === 'number' ? String(stored) : '')}
              invalid={scope.errors['detection.rate_fps'] !== undefined}
              describedBy={describedBy}
              onChange={(text) => {
                const value = parseNumber(text);
                scope.setDraft('detection.rate_fps', {
                  text,
                  wire: value,
                  complete: value !== null,
                });
              }}
            />
          );
        }}
      </CameraSettingCell>
    ),
  },
  {
    key: 'source',
    header: 'Woken by',
    info: <WakeInfo />,
    // The mark, a field of one line and the reset: short words, the whole in the field's title, so
    // the row keeps the table's height. At 1280 its longest
    // words, "Camera events", fit whole beside the mark and the reset; Camera takes what is left.
    width: 178,
    render: (row) => <WakeCell row={row} />,
  },
  {
    key: 'decode',
    header: 'Decode',
    info: 'Milliseconds to decode one frame of the sub stream, and the frames a second decoded (in the title of the figure). Decoding costs in proportion to the frame rate.',
    // Its header and (i) take 90 px; the figure ("10.3 ms") less. The rate is in the title
    // ("10.3 ms at 6.0 fps"), so the cell is one line.
    width: 92,
    render: (row) => (
      <span title={decodeText(row.status) ?? undefined}>
        <Figure text={ms(row.status.decodeMsPerFrame) ?? fps(row.status.decodedFps)} />
      </span>
    ),
  },
  {
    key: 'inference',
    header: 'Inference',
    info: 'Milliseconds the detector takes on one frame.',
    // Its header and (i) take 98 px; the figure ("12.4 ms") far less.
    width: 100,
    render: (row) => <Figure text={ms(row.status.inferenceMs)} />,
  },
  {
    key: 'shed',
    // The window in the header, the unit in the cell ("120 frames"). "Shed, last hour" (the phone's
    // label) would not fit beside the other columns at 1280.
    header: 'Shed/hour',
    info: 'A count of frames, not a share: the frames due for detection in the last hour that were dropped because the detector was still busy with an earlier one.',
    width: 108,
    render: (row) => <Figure text={frames(row.status.shedFramesHour)} />,
  },
  {
    key: 'feed',
    header: 'Feed',
    // One short word on one line ("Receiving", "Away", "Off"), the whole state in its title and
    // read out, so every row keeps the table's height.
    minWidth: 80,
    render: (row) => <FeedCell camera={row.status} />,
  },
];

/** The cameras on a phone: a card each, with the same settings as rows and the figures under them. */
function CameraCard({ row }: { row: CellRow }) {
  const scope = useCameraScope(row.status.camera);
  const wake = useWake();
  const { status } = row;
  return (
    <SettingGroup title={row.name}>
      {
        scope?.settings ? (
          <CompactRows value>
            <OnOffSetting
              scope={scope}
              layer="camera"
              path="detection.enabled"
              label={DETECTION_LABELS['detection.enabled']}
            />
            <NumberSetting
              scope={scope}
              layer="camera"
              path="detection.rate_fps"
              label="Rate cap"
              info={RATE_INFO}
              unit="fps"
              min={1}
              max={10}
            />
            <AloneOrSomeSetting
              scope={scope}
              layer="camera"
              path="detection.wake"
              label={DETECTION_LABELS['detection.wake']}
              info={wake.info}
              shape={wake.shape}
              format={wake.words}
            />
          </CompactRows>
        ) : null /* A first load shows nothing (README rule 24). */
      }
      <KeyValueList
        items={[
          { key: 'decode', label: 'Decode', value: ms(status.decodeMsPerFrame) ?? NOT_MEASURED },
          { key: 'inference', label: 'Inference', value: ms(status.inferenceMs) ?? NOT_MEASURED },
          {
            key: 'fps',
            label: 'Decoded',
            value: fps(status.decodedFps) ?? NOT_MEASURED,
          },
          {
            key: 'shed',
            label: 'Shed, last hour',
            value: frames(status.shedFramesHour) ?? NOT_MEASURED,
          },
          { key: 'feed', label: 'Feed', value: feedText(status) },
        ]}
      />
    </SettingGroup>
  );
}

// ---------- The advice ----------

function CameraAdvice({ row }: { row: CellRow }) {
  const scope = useCameraScope(row.status.camera);
  const wake = scope?.settings ? wakeOf(current(scope, 'detection.wake')) : row.status.wake;
  const lines: ReactNode[] = [];
  if (row.status.note) lines.push(<span key="note">{row.status.note}</span>);
  if (row.status.lowerSubFpsAdvised) {
    lines.push(
      <a key="fps" className={settingStyles.link} href={cameraHref(row.status.camera, 'streams')}>
        Lower this camera's sub stream to 5–10 fps; decoding costs in proportion to the frame rate
      </a>,
    );
  }
  if (suggestsCameraMotion(row.status, wake)) {
    lines.push(
      <Button
        key="motion"
        variant="link"
        aria-label={`Use the camera's own motion events on ${row.name}`}
        disabled={!scope?.settings || scope.pending}
        onClick={() => {
          scope?.setDraft('detection.wake', { wire: cameraEventsWake(wake), complete: true });
        }}
      >
        Use the camera's own motion events
      </Button>,
    );
  }
  if (lines.length === 0) return null;
  return (
    <li className={styles.advice}>
      <span className={styles.adviceCamera}>{row.name}</span>
      {lines.map((line, index) => (
        <span key={index} className={styles.adviceLine}>
          {line}
        </span>
      ))}
    </li>
  );
}

/** Whether a camera has anything to say in the advice: a note, or a suggestion. */
function hasAdvice(camera: CameraStatus): boolean {
  return (
    camera.note !== null || camera.lowerSubFpsAdvised || suggestsCameraMotion(camera, camera.wake)
  );
}

// ---------- The page ----------

function runsOn(status: IntelligenceStatus | null, failed: boolean): string | null {
  if (status === null) return failed ? 'Not running: the status cannot be read' : null;
  if (!status.cameras.some((camera) => camera.enabled)) {
    return 'Not running: no camera has detection on';
  }
  if (!status.running) return 'Not running: the AI host does not answer';
  return null;
}

function StatusCard({
  status,
  failed,
  configured,
}: {
  status: IntelligenceStatus | null;
  failed: boolean;
  configured: string | null;
}) {
  const notRunning = runsOn(status, failed);
  const entry = status?.models.find((model) => model.name === status.model);
  const refused = status?.models.find(
    (model) => model.refused !== null && model.name === configured,
  );
  return (
    <SettingGroup title="Detection status">
      {status === null &&
      !failed ? null /* A first load shows nothing (README rule 24). */ : notRunning !== null ? (
        <SettingNote>{notRunning}</SettingNote>
      ) : (
        status && (
          <KeyValueList
            items={[
              {
                key: 'device',
                label: 'Detection runs on',
                value: status.device ? DEVICE_WORDS[status.device] : NOT_REPORTED,
              },
              {
                key: 'model',
                label: 'Model',
                value: status.model
                  ? `${status.model}${status.modelVersion ? `, version ${status.modelVersion}` : ''}`
                  : 'None loaded',
              },
              ...(entry
                ? [
                    { key: 'licence', label: 'Licence', value: recorded(entry.licence) },
                    { key: 'trained', label: 'Trained on', value: recorded(entry.trainingData) },
                  ]
                : []),
              {
                key: 'loaded',
                label: 'State',
                value: status.modelLoaded
                  ? 'Model loaded'
                  : 'Model unloaded (loads on the next motion)',
              },
            ]}
          />
        )
      )}
      {refused && (
        <Callout tone="warning">
          The AI host refused the model {refused.name}: {refused.refused}
        </Callout>
      )}
    </SettingGroup>
  );
}

/** A registry fact as recorded; an empty one says so. */
function recorded(fact: string): string {
  return fact === '' ? 'Not recorded' : fact;
}

/** The model library alone (a search result). */
export function IntelligenceModelCard({ scope }: { scope: SettingsScope }) {
  return <ModelLibrarySection scope={scope} />;
}

/** The global detection settings: their card on the page, and alone as a search result. */
export function DetectionCard({ scope }: { scope: SettingsScope }) {
  if (!useDetectionGroupDrawn('intelligence.detection')) return null;
  return (
    <SettingGroup title="Detection">
      <DetectionRows scope={scope} layer="global" />
      <WeakDetectionRows scope={scope} />
      <ModuleSettings target="intelligence.detection" scope={scope} />
    </SettingGroup>
  );
}

/**
 * Analysis replay (Task 6's settings, drawn here by 9b): the longest span a replay takes, the
 * warm-up before it, and how much a replay may slow live analysis. Global only, an administrator's.
 */
export function ReplaySettingsCard({ scope }: { scope: SettingsScope }) {
  const { t } = useTranslation('core');
  return (
    <SettingGroup title={t('analysisReplay.settings.title')}>
      <NumberSetting
        scope={scope}
        layer="global"
        path="analysis.replay_max_seconds"
        label={t('analysisReplay.settings.maxSeconds')}
        unit={t('analysisReplay.settings.seconds')}
        min={10}
        max={600}
      />
      <NumberSetting
        scope={scope}
        layer="global"
        path="analysis.replay_preroll_seconds"
        label={t('analysisReplay.settings.preroll')}
        unit={t('analysisReplay.settings.seconds')}
        min={0}
        max={30}
      />
      <NumberSetting
        scope={scope}
        layer="global"
        path="analysis.replay_live_impact_percent"
        label={t('analysisReplay.settings.liveImpact')}
        unit="%"
        min={1}
        max={100}
      />
    </SettingGroup>
  );
}

function LoadCard({ status }: { status: IntelligenceStatus | null }) {
  if (status === null) return null;
  const capacity = status.capacityEstimate;
  return (
    <SettingGroup
      title="Load"
      info="What the server measured while detection ran. The GPU figures are shown as the system reports them; nothing acts on them."
    >
      <KeyValueList
        items={[
          {
            key: 'capacity',
            label: 'Capacity',
            value:
              capacity === null || capacity <= 0
                ? NOT_MEASURED
                : `This server can analyse about ${String(capacity)} camera${capacity === 1 ? '' : 's'} at 5 fps`,
          },
          {
            key: 'gpu',
            label: 'GPU busy',
            value:
              status.gpuBusy === null
                ? NOT_REPORTED
                : `${String(Math.round(status.gpuBusy * 100))} %`,
          },
          {
            key: 'memory',
            label: 'GPU memory',
            value:
              status.gpuMemoryBytes === null ? NOT_REPORTED : formatBytes(status.gpuMemoryBytes),
          },
        ]}
      />
    </SettingGroup>
  );
}

function DatasetCard({
  status,
  onCleared,
}: {
  status: IntelligenceStatus | null;
  onCleared: () => void;
}) {
  const api = useApi();
  const [failure, setFailure] = useState<string | null>(null);
  const [clearing, setClearing] = useState(false);
  if (status === null) return null;
  const { count, bytes } = status.wrongDetections;
  const counted = `${String(count)} detection${count === 1 ? '' : 's'}`;
  return (
    <SettingGroup
      title="Wrong detections"
      info="Detections people marked as wrong are kept on this server with their pictures, to train a better model later."
    >
      <SettingNote>{count === 0 ? 'None kept.' : `${counted}, ${formatBytes(bytes)}`}</SettingNote>
      {failure !== null && <Callout tone="danger">{failure}</Callout>}
      <div>
        <ConfirmAction
          label="Clear the dataset"
          title="Clear the dataset?"
          confirmLabel="Clear the dataset"
          destructive
          disabled={count === 0 || clearing}
          onConfirm={() => {
            setClearing(true);
            setFailure(null);
            api.clearWrongDetections().then(
              () => {
                setClearing(false);
                onCleared();
              },
              (error: unknown) => {
                setClearing(false);
                const problem = describeError(error);
                setFailure([problem.title, problem.detail].filter(Boolean).join('. '));
              },
            );
          }}
        >
          The {counted} marked as wrong ({formatBytes(bytes)}) and their pictures are deleted from
          this server. The events and the recordings stay.
        </ConfirmAction>
      </div>
    </SettingGroup>
  );
}

/** Reads the AI host's status now and every 5 s while the page is shown. */
function useIntelligence() {
  const api = useApi();
  const [status, setStatus] = useState<IntelligenceStatus | null>(null);
  const [failed, setFailed] = useState(false);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  const refresh = useCallback(() => {
    api.getIntelligence().then(
      (next) => {
        if (!mounted.current) return;
        setStatus((last) => (JSON.stringify(last) === JSON.stringify(next) ? last : next));
        setFailed(false);
      },
      () => {
        if (mounted.current) setFailed(true);
      },
    );
  }, [api]);
  useEffect(() => {
    refresh();
    const whenShown = () => {
      if (document.visibilityState !== 'hidden') refresh();
    };
    const timer = setInterval(whenShown, INTELLIGENCE_POLL_MS);
    document.addEventListener('visibilitychange', whenShown);
    return () => {
      clearInterval(timer);
      document.removeEventListener('visibilitychange', whenShown);
    };
  }, [refresh]);
  return { status, failed, refresh };
}

/**
 * The page's one Save bar: the global layer (the model, the Detection card) and every camera's own
 * layer of the table, counted, saved and discarded together (a setting in a
 * table joins the screen's Save bar). It tells the page how many camera changes it holds, for the
 * warning on leaving.
 */
function PageSaveBar({
  scope,
  names,
  tab,
  onDirty,
  hidden,
}: {
  scope: SettingsScope;
  /** The tab shown: its rows are here, another tab's refusal links to that tab and row. */
  tab: IntelligenceTabId;
  names: ReadonlyMap<string, string>;
  onDirty?: (count: number) => void;
  /** While a settings search shows: the page stays, its edits kept, and the area's bar shows. */
  hidden: boolean;
}) {
  const modules = useModules();
  return (
    <LayersSaveBar
      scope={scope}
      names={names}
      places={settingPlaces(modules)}
      ownPaths={intelligenceTabPaths(tab, modules)}
      onDirty={onDirty}
      hidden={hidden}
    />
  );
}

/** The Models tab with detection off on every camera and no module on: where to switch it on. */
function NothingRuns() {
  const { t } = useTranslation('core');
  return (
    <EmptyState
      icon={ScanEye}
      action={{
        label: t('detectionModule.openDetection'),
        onClick: () => {
          navigate(intelligenceTabHref('detection'));
        },
      }}
    >
      {t('detectionModule.offEverywhere')}
    </EmptyState>
  );
}

/**
 * Settings › Intelligence: what detection runs on and with which model, what it costs per camera,
 * how many cameras the server can analyse, the advice, and the dataset of wrong detections, in
 * section tabs (module settings tabs, Task 1): Detection, Analysis budget, Models, then one tab per
 * module, its one home (Task 2). The status card stays above the panels. The global layer's drafts
 * are the area's and the cameras' are the provider's, drawn around every panel: a draft survives a
 * tab switch, and the one Save bar saves them all. With detection off on every
 * camera its cards are not drawn (1f Task 4, Q8): the Detection tab is then detection's home as a
 * module's tab is, where it is switched back on.
 */
export function IntelligenceSection({
  tab,
  family = null,
  idBase,
  scope,
  names,
  devices = null,
  devicesFailure = null,
  onDirty,
  onSaved,
  onCamerasKnown,
  searching = false,
}: {
  /** The tab shown: `detection`, `budget`, `models`, or a module's id. */
  tab: IntelligenceTabId;
  /** On the Models tab, the model family to land on (`#/settings/intelligence/models/<family>`). */
  family?: string | null;
  /** The tabs' id base: the panel is labelled by its tab. */
  idBase: string;
  scope: SettingsScope;
  names: ReadonlyMap<string, string>;
  /** The cameras, for a module's Cameras list; null while they are read. */
  devices?: readonly Device[] | null;
  /** Why the cameras could not be read: a module's tab says so where its Cameras would be. */
  devicesFailure?: string | null;
  /** How many changes the camera table holds: the settings area asks before they are lost. */
  onDirty?: (count: number) => void;
  /** After a camera's layer is saved: the area reads "Settings saved" out. */
  onSaved?: () => void;
  /** Whether every camera the page draws a layer for is known yet; false again as the page goes. */
  onCamerasKnown?: (known: boolean) => void;
  /** A settings search shows over the page, which stays (hidden) with its edits. */
  searching?: boolean;
}) {
  const { status, failed, refresh } = useIntelligence();
  const phone = useMediaQuery(PHONE_QUERY);
  const rows = useMemo<CellRow[]>(
    () =>
      (status?.cameras ?? []).map((camera) => ({
        status: camera,
        name: names.get(camera.camera) ?? camera.camera,
      })),
    [status, names],
  );
  // Every camera's layer, those of the cameras list first (a module's Cameras list needs each), then
  // any camera only the AI host reports.
  const ids = useMemo(() => {
    const listed = (devices ?? []).map((device) => device.id);
    return [
      ...listed,
      ...rows.map((row) => row.status.camera).filter((id) => !listed.includes(id)),
    ];
  }, [devices, rows]);
  // The cameras are all known once the cameras list and the AI host's status are read (or cannot
  // be): until then a camera more nests one layer more, and everything under the layers is drawn
  // anew. A search's jump into a tab waits for it, so the row it focuses stays.
  const camerasKnown = (devices !== null || devicesFailure !== null) && (status !== null || failed);
  const reportKnown = useRef(onCamerasKnown);
  useEffect(() => {
    reportKnown.current = onCamerasKnown;
  });
  useEffect(() => {
    reportKnown.current?.(camerasKnown);
  }, [camerasKnown]);
  useEffect(
    () => () => {
      reportKnown.current?.(false);
    },
    [],
  );
  const configured = scope.stored(MODEL_PATH)?.value;
  const advised = rows.filter((row) => hasAdvice(row.status));
  // Q8 (1f Task 4): with detection off on every camera its cards are not drawn; its tab is then its
  // home as a module's tab is.
  const detecting = useDetectionShown();
  const modules = useModules();
  const homeId = tab === 'detection' ? (detecting ? null : DETECTION) : tab;
  const home = modules.find((module) => module.id === homeId);
  // Each camera's own layer holds detection's rows and every module's switch and camera rows.
  const cameraPaths = useMemo(
    () => [
      ...new Set([
        ...DETECTION_PATHS,
        ...moduleSwitches(modules),
        ...cameraContributedPaths(modules),
      ]),
    ],
    [modules],
  );
  // A module on runs on the AI host with detection off: where it runs stays said.
  const tier2 = [...modulesOn(modules)].some((id) => id !== DETECTION);
  // 1f Task 19: the modules, the budget, the backlog and the re-analysis are an administrator's.
  const admin = usePermissions().isAdmin;
  const { backlog, readAt, stale, reloadStale } = useTier2(tier2 && admin);
  const showDetection = tab === 'detection' && detecting;
  const showBudget = tab === 'budget' && tier2 && admin;
  const showModels = tab === 'models' && (detecting || tier2);
  return (
    <div className={styles.page}>
      {(detecting || tier2) && (
        <StatusCard
          status={status}
          failed={failed}
          configured={typeof configured === 'string' ? configured : null}
        />
      )}
      <TabPanel idBase={idBase} value={tab} className={styles.page}>
        {/* Nothing runs on the AI host: the Models tab has none to list, and says where to start. */}
        {tab === 'models' && !showModels && <NothingRuns />}
        {(showDetection || showBudget || showModels) && (
          <SectionForm scope={scope} name="Intelligence">
            {showModels && (
              <ModelLibrarySection scope={scope} detector={detecting} family={family} />
            )}
            {showDetection && <DetectionCard scope={scope} />}
            {showDetection && admin && <ReplaySettingsCard scope={scope} />}
            {showBudget && <BudgetCard scope={scope} backlog={backlog} readAt={readAt} />}
          </SectionForm>
        )}
        {showBudget && (
          <BacklogCard
            backlog={backlog}
            readAt={readAt}
            names={names}
            modules={modules}
            phone={phone}
          />
        )}
        {showBudget && (
          <ReindexCard
            modules={modules}
            names={names}
            stale={stale}
            phone={phone}
            onRunDone={reloadStale}
          />
        )}
        {showDetection && <LoadCard status={status} />}
        {showDetection && rows.length === 0 && status !== null ? (
          // A first load shows nothing.
          <SettingGroup title="Cameras">
            <EmptyState icon={Camera}>No cameras yet</EmptyState>
          </SettingGroup>
        ) : null}
        {/*
         * The cameras' layers are drawn once the cameras are known, around the camera cards only:
         * they nest a layer per camera, and the cards above stay drawn when the cameras come. The
         * provider is drawn on every tab, so the cameras' drafts survive a tab switch.
         */}
        <CameraScopesProvider cameras={ids} global={scope} ownPaths={cameraPaths} onSaved={onSaved}>
          {home && (
            <ModuleTab
              module={home}
              global={scope}
              // Not read yet, or not readable: the tab reads the saved reach, never an empty list.
              devices={devices === null || devicesFailure !== null ? undefined : devices}
              devicesFailure={devicesFailure}
            />
          )}
          {showDetection && rows.length > 0 && (
            // On a phone each camera is a card of its own under the heading, not a card in a card.
            <SettingGroup title="Cameras" variant={phone ? 'plain' : 'card'}>
              {phone ? (
                <div className={styles.cards}>
                  {rows.map((row) => (
                    <CameraCard key={row.status.camera} row={row} />
                  ))}
                </div>
              ) : (
                <Table
                  label="Cameras"
                  columns={COLUMNS}
                  rows={rows}
                  rowKey={(row) => row.status.camera}
                />
              )}
            </SettingGroup>
          )}
          {showDetection && advised.length > 0 && (
            <SettingGroup title="Advice">
              <ul className={styles.adviceList}>
                {advised.map((row) => (
                  <CameraAdvice key={row.status.camera} row={row} />
                ))}
              </ul>
            </SettingGroup>
          )}
          {showDetection && <DatasetCard status={status} onCleared={refresh} />}
          <PageSaveBar scope={scope} names={names} tab={tab} onDirty={onDirty} hidden={searching} />
        </CameraScopesProvider>
      </TabPanel>
    </div>
  );
}
