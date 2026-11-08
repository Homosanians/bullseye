import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from 'react';
import { Camera } from 'lucide-react';
import { useApi } from '../../api/context';
import { settingDefault } from '../../api/settingDefaults';
import type { IntelligenceStatus, SettingData } from '../../api/types';
import { EmptyState } from '../../components/EmptyState';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { choiceLocked, toggleChoice } from '../../components/checklistRules';
import { ConfirmAction, ConfirmDialog } from '../../components/ConfirmDialog';
import { NumberField } from '../../components/NumberField';
import { Select } from '../../components/Select';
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
  FaceRecognitionRow,
  DetectionRows,
  MODEL_LABEL,
  MODEL_PATH,
  RATE_INFO,
  WAKE_ALWAYS,
  WAKE_CHOICES,
  WAKE_INFO,
  wakeWords,
} from './DetectionSettings';
import {
  caption,
  ChecklistSetting,
  ChoiceSetting,
  choiceText,
  current,
  NumberSetting,
  OnOffSetting,
  parseNumber,
  SettingCell,
} from './fields';
import styles from './intelligence.module.css';
import settingStyles from './settings.module.css';
import { ModulesCard } from './ModulesCard';
import { SaveBar, SectionForm } from './SectionForm';
import { SECTION_PATHS, SETTING_PLACES } from './sections';
import { ownsPath, useSettingsScope, type SettingsScope } from './useSettingsScope';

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
  return WAKE_CHOICES.map((choice) => choice.value).filter((one) => values.includes(one));
};

/**
 * "Woken by" in a table cell: a dropdown with a checkbox per choice, ticked by the same rules as the settings row.
 */
function WakeSelect({
  scope,
  named,
  describedBy,
}: {
  scope: SettingsScope;
  named: string;
  describedBy: string | undefined;
}) {
  const ticked = new Set(wakeOf(current(scope, 'detection.wake')));
  const rules = { exclusive: WAKE_ALWAYS, keepOne: true };
  return (
    <Select
      label={named}
      hideLabel
      multiple
      options={WAKE_CHOICES.map((choice) => ({
        ...choice,
        disabled: choiceLocked(choice.value, ticked, rules),
      }))}
      values={[...ticked]}
      invalid={scope.errors['detection.wake'] !== undefined}
      describedBy={describedBy}
      onToggle={(choice, on) => {
        const next = toggleChoice(
          WAKE_CHOICES.map((one) => one.value),
          ticked,
          choice,
          on,
          rules,
        );
        if (next !== null) scope.setDraft('detection.wake', { wire: next, complete: true });
      }}
    />
  );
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

// ---------- Each camera's own layer, saved with the page's Save bar ----------

const CameraScopes = createContext<ReadonlyMap<string, SettingsScope>>(new Map());

/** The settings layer of one camera on this page; undefined until its provider is drawn. */
const useCameraScope = (camera: string) => useContext(CameraScopes).get(camera);

function CameraScope({
  camera,
  global,
  onSaved,
  children,
}: {
  camera: string;
  global: SettingsScope;
  onSaved?: () => void;
  children: ReactNode;
}) {
  const api = useApi();
  const parent = useContext(CameraScopes);
  const scope = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings(camera),
    update: (request) => api.updateCameraSettings(camera, request),
    ownPaths: DETECTION_PATHS,
    inheritedValue: (path) => {
      const value = global.stored(path);
      return value === undefined ? settingDefault(path) : value.value;
    },
    onSaved,
  });
  const value = useMemo(() => new Map(parent).set(camera, scope), [parent, camera, scope]);
  return <CameraScopes value={value}>{children}</CameraScopes>;
}

/** Each camera's layer for everything under it: the table's cells, the phone's cards and the advice. */
function CameraScopesProvider({
  cameras,
  global,
  onSaved,
  children,
}: {
  cameras: readonly string[];
  global: SettingsScope;
  onSaved?: () => void;
  children: ReactNode;
}) {
  const [first, ...rest] = cameras;
  if (first === undefined) return children;
  return (
    <CameraScope key={first} camera={first} global={global} onSaved={onSaved}>
      <CameraScopesProvider cameras={rest} global={global} onSaved={onSaved}>
        {children}
      </CameraScopesProvider>
    </CameraScope>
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

/** "4.2 ms at 5 fps": what a frame costs to decode, and how many are decoded a second. */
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

const COLUMNS: readonly TableColumn<CellRow>[] = [
  { key: 'name', header: 'Camera', minWidth: 88, render: (row) => row.name },
  {
    key: 'enabled',
    header: 'Detection',
    width: 88,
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
    width: 140,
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
    info: WAKE_INFO,
    width: 116,
    render: (row) => (
      <CameraSettingCell
        camera={row.status.camera}
        name={row.name}
        path="detection.wake"
        label={DETECTION_LABELS['detection.wake']}
        format={wakeWords}
      >
        {(scope, named, describedBy) => (
          <WakeSelect scope={scope} named={named} describedBy={describedBy} />
        )}
      </CameraSettingCell>
    ),
  },
  {
    key: 'decode',
    header: 'Decode',
    info: 'Milliseconds to decode one frame of the sub stream, and the frames a second decoded. Decoding costs in proportion to the frame rate.',
    width: 116,
    render: (row) => <Figure text={decodeText(row.status)} />,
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
    width: 106,
    render: (row) => <Figure text={frames(row.status.shedFramesHour)} />,
  },
  {
    key: 'feed',
    header: 'Feed',
    // A state in words: it takes two lines where it needs them ("Away from home" at 1280), and a
    // longer one gives way to an ellipsis, the whole in its title.
    minWidth: 80,
    wrap: true,
    // A PTZ camera away from home says that first: it is why its zones pause. The whole state is in the title.
    render: (row) => (
      <span title={feedText(row.status)}>
        {row.status.ptzAway ? 'Away from home' : feedText(row.status)}
      </span>
    ),
  },
];

/** The cameras on a phone: a card each, with the same settings as rows and the figures under them. */
function CameraCard({ row }: { row: CellRow }) {
  const scope = useCameraScope(row.status.camera);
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
            <ChecklistSetting
              scope={scope}
              layer="camera"
              path="detection.wake"
              label={DETECTION_LABELS['detection.wake']}
              info={WAKE_INFO}
              choices={WAKE_CHOICES}
              exclusive={WAKE_ALWAYS}
              keepOne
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
              ...(entry && entry.licence !== ''
                ? [{ key: 'licence', label: 'Licence', value: entry.licence }]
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

function modelLabel(model: IntelligenceStatus['models'][number]): string {
  const facts = [model.family, model.version === '' ? '' : `version ${model.version}`].filter(
    (fact) => fact !== '',
  );
  return facts.length === 0 ? model.name : `${model.name} (${facts.join(', ')})`;
}

/** A registry entry's licence and training data, as recorded. */
function licenceWords(model: IntelligenceStatus['models'][number]): string {
  return `${model.name}: licence ${model.licence === '' ? 'not recorded' : model.licence}; trained on ${
    model.trainingData === '' ? 'data not recorded' : model.trainingData
  }.`;
}

function ModelCard({ scope, status }: { scope: SettingsScope; status: IntelligenceStatus | null }) {
  const [asking, setAsking] = useState<string | null>(null);
  // Confirmed: the choice is written as soon as its edit is in the layer.
  const saveModel = useRef(false);
  useEffect(() => {
    if (!saveModel.current || scope.draft[MODEL_PATH] === undefined) return;
    saveModel.current = false;
    scope.save([MODEL_PATH]);
  });
  const value = choiceText(current(scope, MODEL_PATH));
  const models = status?.models ?? [];
  // The reset to the default model is a switch too: it asks the same question before it is written.
  const resetting = scope.draft[MODEL_PATH]?.inherit === true;
  const target = asking ?? (resetting ? value : null);
  const choices = [
    ...models.map((model) => ({
      value: model.name,
      label: model.refused === null ? modelLabel(model) : `${modelLabel(model)}, refused`,
      disabled: model.refused !== null && model.name !== value,
      info: licenceWords(model),
    })),
    ...(value !== '' && !models.some((model) => model.name === value)
      ? [{ value, label: `${value} (not in the AI host's list)` }]
      : []),
  ];
  const refused = models.filter((model) => model.refused !== null);
  return (
    <SettingGroup title="Model">
      <ChoiceSetting
        scope={scope}
        layer="global"
        path={MODEL_PATH}
        label={MODEL_LABEL}
        look="radios"
        choices={choices}
        onChoose={(next) => {
          if (next !== value) setAsking(next);
          return false;
        }}
      >
        {refused.map((model) => (
          <SettingNote key={model.name}>
            {model.name} is refused: {model.refused}
          </SettingNote>
        ))}
      </ChoiceSetting>
      {target !== null && (
        <ConfirmDialog
          title={`Switch the model to ${target}?`}
          confirmLabel="Switch the model"
          onCancel={() => {
            if (asking === null) scope.discard([MODEL_PATH]);
            setAsking(null);
          }}
          onConfirm={() => {
            if (asking !== null) scope.setDraft(MODEL_PATH, { wire: asking, complete: true });
            setAsking(null);
            saveModel.current = true;
          }}
        >
          Live tracks end and the new model loads; objects already stored keep their model.
        </ConfirmDialog>
      )}
    </SettingGroup>
  );
}

/** The model card alone (a search result): it reads the AI host's list itself. */
export function IntelligenceModelCard({ scope }: { scope: SettingsScope }) {
  const { status } = useIntelligence();
  return <ModelCard scope={scope} status={status} />;
}

/** The global detection settings: their card on the page, and alone as a search result. */
export function DetectionCard({ scope }: { scope: SettingsScope }) {
  return (
    <SettingGroup title="Detection">
      <DetectionRows scope={scope} layer="global" />
      <FaceRecognitionRow scope={scope} layer="global" />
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
                : `This box can analyse about ${String(capacity)} camera${capacity === 1 ? '' : 's'} at 5 fps`,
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
  onDirty,
  hidden,
}: {
  scope: SettingsScope;
  names: ReadonlyMap<string, string>;
  onDirty?: (count: number) => void;
  /** While a settings search shows: the page stays, its edits kept, and the area's bar shows. */
  hidden: boolean;
}) {
  const cameras = [...useContext(CameraScopes).entries()].map(([id, camera]) => ({
    scope: camera,
    name: names.get(id) ?? id,
  }));
  const count = cameras.reduce((sum, camera) => sum + camera.scope.changed().length, 0);
  const report = useRef(onDirty);
  useEffect(() => {
    report.current = onDirty;
  });
  useEffect(() => {
    report.current?.(count);
  }, [count]);
  useEffect(
    () => () => {
      report.current?.(0);
    },
    [],
  );
  if (scope.settings === null || hidden) return null;
  return (
    <SaveBar
      scope={scope}
      names={names}
      places={SETTING_PLACES}
      isHere={(path) => ownsPath(SECTION_PATHS.intelligence ?? [], path)}
      alsoSaves={cameras}
    />
  );
}

/**
 * Settings › Intelligence: what detection runs on and with which model, what it costs per camera,
 * how many cameras the box can analyse, the advice, and the dataset of wrong detections. The model
 * and the Detection card edit the global layer, the camera table each camera's own; one Save bar
 * saves them all.
 */
export function IntelligenceSection({
  scope,
  names,
  onDirty,
  onSaved,
  searching = false,
}: {
  scope: SettingsScope;
  names: ReadonlyMap<string, string>;
  /** How many changes the camera table holds: the settings area asks before they are lost. */
  onDirty?: (count: number) => void;
  /** After a camera's layer is saved: the area reads "Settings saved" out. */
  onSaved?: () => void;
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
  const ids = useMemo(() => rows.map((row) => row.status.camera), [rows]);
  const configured = scope.stored(MODEL_PATH)?.value;
  const advised = rows.filter((row) => hasAdvice(row.status));
  return (
    <div className={styles.page}>
      <StatusCard
        status={status}
        failed={failed}
        configured={typeof configured === 'string' ? configured : null}
      />
      <SectionForm scope={scope} name="Intelligence">
        <ModelCard scope={scope} status={status} />
        <DetectionCard scope={scope} />
        <ModulesCard scope={scope} />
      </SectionForm>
      <LoadCard status={status} />
      {rows.length === 0 && status !== null ? (
        // The cameras' layers are drawn around the cards once the cameras are known: the table is
        // drawn once, inside them, and not drawn again when they come. A first load shows nothing.
        <SettingGroup title="Cameras">
          <EmptyState icon={Camera}>No cameras yet</EmptyState>
        </SettingGroup>
      ) : null}
      <CameraScopesProvider cameras={ids} global={scope} onSaved={onSaved}>
        {rows.length > 0 && (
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
        {advised.length > 0 && (
          <SettingGroup title="Advice">
            <ul className={styles.adviceList}>
              {advised.map((row) => (
                <CameraAdvice key={row.status.camera} row={row} />
              ))}
            </ul>
          </SettingGroup>
        )}
        <DatasetCard status={status} onCleared={refresh} />
        <PageSaveBar scope={scope} names={names} onDirty={onDirty} hidden={searching} />
      </CameraScopesProvider>
    </div>
  );
}
