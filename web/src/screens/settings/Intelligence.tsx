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
import { useApi } from '../../api/context';
import { settingDefault } from '../../api/settingDefaults';
import type { IntelligenceStatus, SettingData } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { ConfirmAction, ConfirmDialog } from '../../components/ConfirmDialog';
import { InfoTip } from '../../components/InfoTip';
import { NumberField } from '../../components/NumberField';
import { Select } from '../../components/Select';
import {
  CompactRows,
  SettingGroup,
  SettingMark,
  SettingNote,
  SettingResetButton,
} from '../../components/SettingRow';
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
  DetectionRows,
  MODEL_LABEL,
  MODEL_PATH,
  MOTION_SOURCE_CHOICES,
  MOTION_SOURCE_INFO,
  MOTION_SOURCE_WORDS,
  RATE_INFO,
} from './DetectionSettings';
import {
  caption,
  choiceText,
  ChoiceSetting,
  current,
  NumberSetting,
  OnOffSetting,
  parseNumber,
} from './fields';
import styles from './intelligence.module.css';
import { SectionForm } from './SectionForm';
import { useSettingsScope, type SettingsScope } from './useSettingsScope';

/** How often the page reads the AI host's status while it is shown. */
export const INTELLIGENCE_POLL_MS = 5000;

/** A camera that sheds more than this share of the frames due for detection is advised to use its own motion events. */
export const SHED_ADVICE_SHARE = 0.1;

/** How long a typed number waits before it is written, so "10" is not written as "1" first. */
const TYPING_SAVE_MS = 500;

type CameraStatus = IntelligenceStatus['cameras'][number];

/** The settings a camera's row on this page writes, at once (no save bar: a switch in a table). */
type RowPath = 'detection.enabled' | 'detection.rate_fps' | 'detection.motion_source';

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

/** Whether the page suggests the camera's own motion events: it sheds over a tenth, and the box's own motion still wakes it. */
export function suggestsCameraMotion(camera: CameraStatus, source: string): boolean {
  const share = shedShare(camera);
  return share !== null && share > SHED_ADVICE_SHARE && source !== 'camera';
}

// ---------- Each camera's own layer, written at once ----------

const CameraScopes = createContext<ReadonlyMap<string, SettingsScope>>(new Map());

/** The settings layer of one camera on this page; undefined until its provider is drawn. */
const useCameraScope = (camera: string) => useContext(CameraScopes).get(camera);

/**
 * Writes a camera's edits as they are made: a choice at once, a typed number once typing stops.
 * The same edits are sent once: a refused value stays marked at its cell until it is changed, and
 * is never sent again on its own.
 */
function useSaveAtOnce(scope: SettingsScope) {
  const changed = scope.changed();
  const edits = JSON.stringify(changed.map((path) => [path, scope.draft[path]]));
  const typing = changed.some((path) => scope.draft[path]?.text !== undefined);
  const latest = useRef(scope);
  const sent = useRef<string | null>(null);
  useEffect(() => {
    latest.current = scope;
  });
  const pending = scope.pending;
  const blocked = scope.notice !== null;
  useEffect(() => {
    if (edits === '[]' || pending || blocked || edits === sent.current) return;
    const timer = setTimeout(
      () => {
        if (!latest.current.complete()) return;
        sent.current = edits;
        latest.current.save();
      },
      typing ? TYPING_SAVE_MS : 0,
    );
    return () => {
      clearTimeout(timer);
    };
  }, [edits, typing, pending, blocked]);
}

function CameraScope({
  camera,
  global,
  children,
}: {
  camera: string;
  global: SettingsScope;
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
  });
  useSaveAtOnce(scope);
  const value = useMemo(() => new Map(parent).set(camera, scope), [parent, camera, scope]);
  return <CameraScopes value={value}>{children}</CameraScopes>;
}

/** Each camera's layer for everything under it: the table's cells, the phone's cards and the advice. */
function CameraScopesProvider({
  cameras,
  global,
  children,
}: {
  cameras: readonly string[];
  global: SettingsScope;
  children: ReactNode;
}) {
  const [first, ...rest] = cameras;
  if (first === undefined) return children;
  return (
    <CameraScope key={first} camera={first} global={global}>
      <CameraScopesProvider cameras={rest} global={global}>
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
 * One setting in a cell of the camera table, with the same layer words as a settings row: the accent
 * mark for the camera's own value, the reset to the global value after the control, and where the
 * value comes from read out with it.
 */
function SettingCell({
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
  const shown = caption(scope, 'camera', path, named, format);
  const describedBy = `intelligence-${camera}-${path}`.replace(/[^A-Za-z0-9_-]/g, '-');
  return (
    <span className={styles.cell} data-setting-path={path}>
      {shown.marked && <SettingMark />}
      {children(scope, named, describedBy)}
      {shown.reset && <SettingResetButton reset={shown.reset} />}
      <span id={describedBy} className="sr-only">
        {[shown.description, scope.errors[path]].filter(Boolean).join(' ')}
      </span>
    </span>
  );
}

const ms = (value: number | null) => (value === null ? null : `${value.toFixed(1)} ms`);

const fps = (value: number | null) => (value === null ? null : `${String(value)} fps`);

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

const feedText = (camera: CameraStatus) =>
  [
    camera.feed ?? (camera.enabled ? 'Not analysed now' : 'Detection off'),
    camera.ptzAway ? 'away from home' : null,
  ]
    .filter(Boolean)
    .join(', ');

const COLUMNS: readonly TableColumn<CellRow>[] = [
  { key: 'name', header: 'Camera', minWidth: 96, render: (row) => row.name },
  {
    key: 'enabled',
    header: 'Detection',
    width: 96,
    render: (row) => (
      <SettingCell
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
      </SettingCell>
    ),
  },
  {
    key: 'rate',
    header: 'Rate cap',
    info: RATE_INFO,
    width: 156,
    render: (row) => (
      <SettingCell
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
      </SettingCell>
    ),
  },
  {
    key: 'source',
    header: 'Woken by',
    info: MOTION_SOURCE_INFO,
    width: 120,
    render: (row) => (
      <SettingCell
        camera={row.status.camera}
        name={row.name}
        path="detection.motion_source"
        label={DETECTION_LABELS['detection.motion_source']}
        format={(value) => MOTION_SOURCE_WORDS[choiceText(value)] ?? choiceText(value)}
      >
        {(scope, named, describedBy) => (
          <Select
            label={named}
            hideLabel
            options={MOTION_SOURCE_CHOICES}
            value={choiceText(current(scope, 'detection.motion_source'))}
            invalid={scope.errors['detection.motion_source'] !== undefined}
            describedBy={describedBy}
            onChange={(event) => {
              scope.setDraft('detection.motion_source', {
                wire: event.target.value,
                complete: true,
              });
            }}
          />
        )}
      </SettingCell>
    ),
  },
  {
    key: 'decode',
    header: 'Decode',
    info: 'Milliseconds to decode one frame of the sub stream, and the frames a second decoded. Decoding costs in proportion to the frame rate.',
    width: 124,
    render: (row) => <Figure text={decodeText(row.status)} />,
  },
  {
    key: 'inference',
    header: 'Inference',
    info: 'Milliseconds the detector takes on one frame.',
    width: 108,
    render: (row) => <Figure text={ms(row.status.inferenceMs)} />,
  },
  {
    key: 'shed',
    header: 'Shed',
    info: 'Frames due for detection in the last hour that were dropped because the detector was still busy with an earlier one.',
    width: 80,
    render: (row) => (
      <Figure
        text={row.status.shedFramesHour === null ? null : String(row.status.shedFramesHour)}
      />
    ),
  },
  {
    key: 'feed',
    header: 'Feed',
    minWidth: 96,
    render: (row) => <span title={feedText(row.status)}>{feedText(row.status)}</span>,
  },
];

/** The cameras on a phone: a card each, with the same settings as rows and the figures under them. */
function CameraCard({ row }: { row: CellRow }) {
  const scope = useCameraScope(row.status.camera);
  const { status } = row;
  return (
    <SettingGroup title={row.name}>
      {scope?.settings ? (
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
          <ChoiceSetting
            scope={scope}
            layer="camera"
            path="detection.motion_source"
            label={DETECTION_LABELS['detection.motion_source']}
            info={MOTION_SOURCE_INFO}
            choices={MOTION_SOURCE_CHOICES}
          />
        </CompactRows>
      ) : (
        <SettingNote>Loading this camera's settings…</SettingNote>
      )}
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
            value: status.shedFramesHour === null ? NOT_MEASURED : String(status.shedFramesHour),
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
  const source = scope?.settings
    ? choiceText(current(scope, 'detection.motion_source'))
    : row.status.motionSource;
  const lines: ReactNode[] = [];
  if (row.status.note) lines.push(<span key="note">{row.status.note}</span>);
  if (row.status.lowerSubFpsAdvised) {
    lines.push(
      <a key="fps" className={styles.link} href={cameraHref(row.status.camera, 'streams')}>
        Lower this camera's sub stream to 5–10 fps; decoding costs in proportion to the frame rate
      </a>,
    );
  }
  if (suggestsCameraMotion(row.status, source)) {
    lines.push(
      <Button
        key="motion"
        variant="link"
        aria-label={`Use the camera's own motion events on ${row.name}`}
        disabled={!scope?.settings || scope.pending}
        onClick={() => {
          scope?.setDraft('detection.motion_source', { wire: 'camera', complete: true });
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
    camera.note !== null ||
    camera.lowerSubFpsAdvised ||
    suggestsCameraMotion(camera, camera.motionSource)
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
      {status === null && !failed ? (
        <SettingNote>Reading the AI host's status…</SettingNote>
      ) : notRunning !== null ? (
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

/** Each registry entry's licence and training data, as recorded. */
function LicencesTip({ models }: { models: IntelligenceStatus['models'] }) {
  if (models.length === 0) return null;
  return (
    <InfoTip about="Licences and training data" placement="bottom" align="start">
      {models.map((model) => (
        <span key={model.name} className={styles.tipLine}>
          {model.name}: licence {model.licence === '' ? 'not recorded' : model.licence}; trained on{' '}
          {model.trainingData === '' ? 'data not recorded' : model.trainingData}.
        </span>
      ))}
    </InfoTip>
  );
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
        after={<LicencesTip models={models} />}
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
 * Settings › Intelligence: what detection runs on and with which model, what it costs per camera,
 * how many cameras the box can analyse, the advice, and the dataset of wrong detections. The
 * Detection card and the model write the global layer (with the save bar); each camera's switch,
 * rate cap and motion source in the table write that camera's own layer at once.
 */
export function IntelligenceSection({
  scope,
  names,
}: {
  scope: SettingsScope;
  names: ReadonlyMap<string, string>;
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
      </SectionForm>
      <LoadCard status={status} />
      {rows.length === 0 ? (
        // The cameras' layers are drawn around the cards once the cameras are known: the table is
        // drawn once, inside them, and not drawn again when they come.
        <SettingGroup title="Cameras">
          <SettingNote>{status === null ? 'Loading cameras…' : 'No cameras yet.'}</SettingNote>
        </SettingGroup>
      ) : null}
      <CameraScopesProvider cameras={ids} global={scope}>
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
      </CameraScopesProvider>
      <DatasetCard status={status} onCleared={refresh} />
    </div>
  );
}
