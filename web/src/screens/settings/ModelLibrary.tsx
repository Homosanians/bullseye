import {
  Fragment,
  createContext,
  useCallback,
  useContext,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import { isModelLinkProgress } from '../../api/shapes';
import {
  MODEL_MAX_FILE_BYTES,
  PROBLEM_AI_UNAVAILABLE,
  PROBLEM_MODEL_LIBRARY,
  type ModelCard,
  type ModelLibraryReason,
  type ModelSet,
  type ModelUsage,
  type ModelLibrary as Library,
  type ModelTest,
} from '../../api/types';
import { StatusText } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { BracketGroup } from '../../components/BracketGroup';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { CellStack } from '../../components/CellStack';
import { ConfirmAction, ConfirmDialog } from '../../components/ConfirmDialog';
import { Group, Groups } from '../../components/Grouping';
import { InfoTip } from '../../components/InfoTip';
import { Select } from '../../components/Select';
import { Skeleton } from '../../components/Skeleton';
import { Modal, ModalActions } from '../../components/Modal';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingGroup, SettingSubheading } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { Table, type TableColumn } from '../../components/Table';
import { TextInput } from '../../components/TextInput';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { useSaveFailures, type SaveFailure } from '../../components/saveFailure';
import { SavingFields } from '../../components/SavingFields';
import { MODULES_CHANGED, useModules, modulesOn } from '../../modules/useModules';
import { formatBytes } from '../dashboardFacts';
import { describeError } from '../errors';
import { DETECTION } from '../../modules/detection/detection';
import { moduleTaskKey, moduleTaskWords } from '../../modules/modelTasks';
import { useModuleWords } from '../../modules/moduleWords';
import { MODEL_PATH } from './DetectionSettings';
import { reindexModules } from './Reindex';
import {
  activeReindex,
  reindexPercent,
  staleHours,
  useReindexState,
} from '../../modules/reindexProgress';
import { caption, choiceText, current } from './fields';
import type { SettingsScope } from './useSettingsScope';
import styles from './modelLibrary.module.css';
import { testSize, toBgr } from '../../video/pictureRows';

/** How often the library is read while a download runs (or a chosen model waits to load), and otherwise. */
export const MODEL_LIBRARY_FAST_MS = 1000;
export const MODEL_LIBRARY_POLL_MS = 5000;

type T = ReturnType<typeof useTranslation<'core'>>['t'];

/**
 * Who keeps a model in use, in the page's words: its module by the name the page shows
 * it under ("In use by Smart search. Choose another model first."), the detector with no module in
 * its own words, and a module the page does not know without a name.
 */
export function inUseWords(
  t: T,
  module: string | null | undefined,
  moduleName: (id: string | null) => string | undefined,
): string {
  if (module == null) return t('modelLibrary.removeInUseByDetector');
  const name = moduleName(module);
  return name === undefined
    ? t('modelLibrary.reasonInUse')
    : t('modelLibrary.removeInUseBy', { module: name });
}

/** Why the library did not do it, in the page's words; anything else in the box's. */
export function modelReason(
  t: T,
  error: unknown,
  moduleName: (id: string | null) => string | undefined = () => undefined,
): string {
  if (error instanceof ApiError) {
    const { type, reason } = error.problem;
    if (type === PROBLEM_AI_UNAVAILABLE) return t('modelLibrary.reasonAiUnavailable');
    if (type === PROBLEM_MODEL_LIBRARY) {
      // The box names who uses it by its module's id (`usedBy`), never in words of its own.
      if (reason === 'InUse') return inUseWords(t, error.problem.usedBy, moduleName);
      const said = reasonWords(t, reason);
      if (said !== null) return said;
    }
    // The server's own body limit answers 413 with no reason of the library's.
    if (error.problem.status === 413) return t('modelLibrary.reasonTooLarge');
  }
  const problem = describeError(error);
  return [problem.title, problem.detail].filter(Boolean).join('. ');
}

function reasonWords(t: T, reason: string | undefined): string | null {
  switch (reason as ModelLibraryReason | undefined) {
    case 'BuiltIn':
      return t('modelLibrary.reasonBuiltIn');
    case 'NoSource':
      return t('modelLibrary.reasonNoSource');
    case 'Present':
      return t('modelLibrary.reasonPresent');
    case 'NoFile':
      return t('modelLibrary.reasonNoFile');
    case 'HashDiffers':
      return t('modelLibrary.reasonHashDiffers');
    case 'TooLarge':
      return t('modelLibrary.reasonTooLarge');
    case 'BadName':
      return t('modelLibrary.reasonBadName');
    case 'BadFamily':
      return t('modelLibrary.reasonBadFamily');
    case 'Taken':
      return t('modelLibrary.reasonTaken');
    case 'NotPending':
      return t('modelLibrary.reasonNotPending');
    case 'NotFound':
      return t('modelLibrary.reasonNotFound');
    case 'NotRun':
      return t('modelLibrary.reasonNotRun');
    case 'SizeChanged':
      return t('modelLibrary.reasonSizeChanged');
    case 'NoSpace':
      return t('modelLibrary.reasonNoSpace');
    case 'Busy':
      return t('modelLibrary.reasonBusy');
    case 'CutOff':
      return t('modelLibrary.reasonCutOff');
    case 'BadLink':
      return t('modelLibrary.reasonBadLink');
    case 'NoAnswer':
      return t('modelLibrary.reasonNoAnswer');
    case 'NotAFile':
      return t('modelLibrary.reasonNotAFile');
    case 'NotPublic':
      return t('modelLibrary.reasonNotPublic');
    case 'NotOnnx':
      return t('modelLibrary.reasonNotOnnx');
    default:
      return null;
  }
}

/** What a model does: the detector's in the core's words, a module's in its module's. */
function taskWords(
  t: T,
  task: string,
  own: (module: string, key: string) => string | null,
): string {
  if (task === 'detect') return t('modelLibrary.taskDetect');
  const at = moduleTaskKey(task);
  return (
    (at === null ? null : own(at.module, at.key)) ??
    moduleTaskWords(task) ??
    t('modelLibrary.taskOther')
  );
}

function formatWords(t: T, family: string): string {
  return knownFormatWords(t, family) ?? family;
}

/** A detector's output format in words; null for a module's own format, which is no word of ours. */
function knownFormatWords(t: T, family: string): string | null {
  switch (family) {
    case 'yolo-e2e':
      return t('modelLibrary.formatYoloE2e');
    case 'yolo':
      return t('modelLibrary.formatYolo');
    case 'detr-post':
      return t('modelLibrary.formatDetr');
    default:
      return null;
  }
}

const inUseBadge = (t: T) => <Badge tone="accent">{t('modelLibrary.inUse')}</Badge>;

/**
 * How a model is used, as a Badge: In use in the accent; a present model another of its role is
 * used over, Not in use, neutral; a module's optional one, Used when needed.
 * A model that is not here has no use to say: its state says it.
 */
function usageBadge(t: T, model: ModelCard): ReactNode {
  if (model.inUse) return inUseBadge(t);
  const present = model.state === 'installed' || model.state === 'built_in';
  if (model.task === 'detect') {
    return present ? (
      <Badge variant="subtle" tone="neutral">
        {t('modelLibrary.usageFallback')}
      </Badge>
    ) : null;
  }
  return usageWords(t, model.usage);
}

/** A module's model's use, or a set's, as a Badge. */
function usageWords(t: T, usage: ModelUsage): ReactNode {
  switch (usage) {
    case 'in_use':
      return inUseBadge(t);
    case 'fallback':
      return (
        <Badge variant="subtle" tone="neutral">
          {t('modelLibrary.usageFallback')}
        </Badge>
      );
    case 'when_needed':
      return <Badge variant="subtle">{t('modelLibrary.usageWhenNeeded')}</Badge>;
    default:
      return null;
  }
}

/** Where a model is, in words: Built in, Installed (Custom), Installing, Not tested yet, Not installed. */
function stateWords(t: T, model: ModelCard): string {
  switch (model.state) {
    case 'built_in':
      return t('modelLibrary.stateBuiltIn');
    case 'installed':
      return model.custom ? t('modelLibrary.custom') : t('modelLibrary.stateInstalled');
    case 'downloading':
      return t('modelLibrary.stateDownloading');
    case 'unconfirmed':
      return t('modelLibrary.stateUnconfirmed');
    default:
      return t('modelLibrary.stateNotInstalled');
  }
}

/** Not tested yet: a state that needs a look, as a warning Badge wherever the row is drawn. */
const untestedBadge = (t: T) => <Badge tone="warning">{t('modelLibrary.stateUnconfirmed')}</Badge>;

/**
 * The state in the row: Not tested yet as a warning Badge, others in words; under it, Not loaded when
 * the AI host did not keep it, or runs another though it is the one chosen.
 */
function StateCell({ model }: { model: ModelCard }) {
  const { t } = useTranslation('core');
  return (
    <CellStack
      value={model.state === 'unconfirmed' ? untestedBadge(t) : stateWords(t, model)}
      detail={
        model.notTakenByAiHost || model.notLoadedByAiHost ? (
          <StatusText tone="warning">{t('modelLibrary.notLoaded')}</StatusText>
        ) : undefined
      }
    />
  );
}

/** The version and the output format, for a row's muted second line; a module's format is not ours to name. */
function versionFamily(t: T, model: ModelCard): string {
  const family = knownFormatWords(t, model.family);
  return family === null
    ? t('modelLibrary.versionOnly', { version: model.version })
    : t('modelLibrary.versionFamily', { version: model.version, family });
}

/**
 * A set of a module's models (its manifest's model choice: Smart search's image and text models):
 * installed and used together, so it is one row, one title, one size and one action, its models
 * joined by a bracket under its title.
 */
export interface ModelSetRow {
  key: string;
  set: ModelSet;
  models: ModelCard[];
}

/** A row of the library: a model, or a set of a module's models. */
export type LibraryRow = ModelCard | ModelSetRow;

const isSet = (row: LibraryRow): row is ModelSetRow => 'models' in row;

/** The library's rows: a set's models as one row, where its first model stands; any other model a row of its own. */
export function libraryRows(models: readonly ModelCard[]): LibraryRow[] {
  const rows: LibraryRow[] = [];
  const sets = new Map<string, ModelSetRow>();
  for (const model of models) {
    if (model.set === null) {
      rows.push(model);
      continue;
    }
    const key = `set:${model.set.setting}=${model.set.value}`;
    const held = sets.get(key);
    if (held) {
      held.models.push(model);
    } else {
      const row: ModelSetRow = { key, set: model.set, models: [model] };
      sets.set(key, row);
      rows.push(row);
    }
  }
  return rows;
}

/** What a set's row says: its one size, its state as a whole, its use, and what its one action does. */
export interface SetFacts {
  size: number;
  state: 'installed' | 'partly' | 'downloading' | 'not_installed';
  usage: ModelUsage;
  /** The model whose `choice` "Use this model" writes; null while the set cannot be chosen. */
  chooser: ModelCard | null;
  /** Its models not installed, and not on their way. */
  missing: ModelCard[];
  downloading: ModelCard[];
}

export function setFacts(models: readonly ModelCard[]): SetFacts {
  const present = models.filter(
    (model) => model.state === 'installed' || model.state === 'built_in',
  );
  const downloading = models.filter((model) => model.state === 'downloading');
  return {
    size: models.reduce((sum, model) => sum + model.size, 0),
    state:
      downloading.length > 0
        ? 'downloading'
        : present.length === models.length
          ? 'installed'
          : present.length === 0
            ? 'not_installed'
            : 'partly',
    usage: models.some((model) => model.usage === 'in_use')
      ? 'in_use'
      : models.some((model) => model.usage === 'fallback')
        ? 'fallback'
        : 'not_used',
    chooser: models.find((model) => model.choice !== null) ?? null,
    missing: models.filter((model) => model.state === 'not_installed'),
    downloading,
  };
}

/**
 * Why a set cannot be used yet: the one model of it missing, by name; every one missing; or all of
 * them here at different versions. Null when it can be used.
 */
export type SetNeed =
  { kind: 'one'; model: string } | { kind: 'all' } | { kind: 'sameVersion' } | null;

export function setNeeds(row: ModelSetRow): SetNeed {
  if (row.set.complete) return null;
  const absent = row.models.filter(
    (model) => model.state !== 'installed' && model.state !== 'built_in',
  );
  if (absent.length === 0) return { kind: 'sameVersion' };
  const [only] = absent;
  return absent.length === 1 && only !== undefined && row.models.length > 1
    ? { kind: 'one', model: only.name }
    : { kind: 'all' };
}

function needWords(t: T, need: SetNeed): string {
  switch (need?.kind) {
    case 'one':
      return t('modelLibrary.useNeedsOne', { model: need.model });
    case 'sameVersion':
      return t('modelLibrary.useNeedsSameVersion');
    default:
      return t('modelLibrary.useNeedsSet');
  }
}

/** A set's state in words, as a whole: Installed, Partly installed, Installing, Not installed. */
function setStateWords(t: T, facts: SetFacts): string {
  switch (facts.state) {
    case 'installed':
      return t('modelLibrary.stateInstalled');
    case 'partly':
      return t('modelLibrary.statePartly');
    case 'downloading':
      return t('modelLibrary.stateDownloading');
    default:
      return t('modelLibrary.stateNotInstalled');
  }
}

/**
 * A model choice waiting for its confirmation: the setting it writes (`detection.model`, or a
 * module's choice setting), the value, its name as people read it, and the module whose choice it is
 * (null for the detector).
 */
interface Choosing {
  path: string;
  value: string;
  label: string;
  module: string | null;
}

/** The names of the models present (installed or built in), as one key. */
const presentModels = (library: Library) =>
  library.models
    .filter((model) => model.state === 'installed' || model.state === 'built_in')
    .map((model) => model.name)
    .sort()
    .join(',');

/** The library, read now and again while the page shows: every second while a download runs. */
export function useModelLibrary() {
  const api = useApi();
  const [library, setLibrary] = useState<Library | null>(null);
  /** The last read failed: `forbidden` for a user who may not manage the box, else `failed`. */
  const [failure, setFailure] = useState<'forbidden' | 'failed' | null>(null);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  // The models present when last read: a model installed or removed changes what a module needs.
  const present = useRef<string | null>(null);
  const refresh = useCallback(() => {
    api.getModelLibrary().then(
      (next) => {
        if (mounted.current) {
          setLibrary((last) => (JSON.stringify(last) === JSON.stringify(next) ? last : next));
          setFailure(null);
          const now = presentModels(next);
          // The box reports "Needs models": the modules are read again, with no reload.
          if (present.current !== null && present.current !== now) {
            window.dispatchEvent(new Event(MODULES_CHANGED));
          }
          present.current = now;
        }
      },
      (error: unknown) => {
        // Cards already drawn stay as they were; the next read tries again.
        if (mounted.current) {
          setFailure(
            error instanceof ApiError && error.problem.status === 403 ? 'forbidden' : 'failed',
          );
        }
      },
    );
  }, [api]);
  // A download, or a model chosen that the AI host has not loaded yet (a switch takes a moment): read
  // every second, so In use moves as soon as the AI host runs it. One it refused for good waits no more.
  const waiting =
    library?.models.some(
      (model) =>
        model.state === 'downloading' || (model.notLoadedByAiHost && !model.refusedByAiHost),
    ) === true;
  useEffect(() => {
    refresh();
    const timer = setInterval(
      () => {
        if (document.visibilityState !== 'hidden') refresh();
      },
      waiting ? MODEL_LIBRARY_FAST_MS : MODEL_LIBRARY_POLL_MS,
    );
    return () => {
      clearInterval(timer);
    };
  }, [refresh, waiting]);
  return { library, failure, refresh };
}

/** A hidden file picker, opened by a button. */
function useFilePicker(accept: string, onPick: (file: File) => void) {
  const input = useRef<HTMLInputElement>(null);
  const picker = (
    <input
      ref={input}
      type="file"
      accept={accept}
      hidden
      onChange={(event) => {
        const file = event.target.files?.[0];
        event.target.value = '';
        if (file) onPick(file);
      }}
    />
  );
  return { picker, open: () => input.current?.click() };
}

/**
 * What a row's controls share with the library: the library read again, "Use this model", a test,
 * and each model's actions in flight, their busy state and their refusals. These live in the
 * library, not in the row, so a row drawn again in another form (the list stacks when its box
 * narrows) keeps an upload going and its button busy or refused.
 */
interface ModelRowActions {
  onChanged: () => void;
  /** "Use this model": the detector's through `detection.model`, a module's fallback through its `choice`. */
  onUse: (model: ModelCard) => void;
  onTest: (model: ModelCard) => void;
  /** A detector is chosen that the AI host does not run: the one it runs offers "Use this model" to go back. */
  chosenNotLoaded: boolean;
  /** True while the list stacks its rows: the version and output format are then in the details. */
  stacked: boolean;
  /** Runs one of a model's actions (`install`, `stop`, `remove`): busy until the library shows its outcome. */
  act: (model: ModelCard, key: string, label: string, run: () => Promise<unknown>) => Promise<void>;
  /** Uploads a model's file, stopped if the library leaves the page. */
  upload: (model: ModelCard, file: File) => void;
  busyOn: (model: ModelCard, key: string) => boolean;
  failureOf: (model: ModelCard, key: string) => SaveFailure | null;
  /** A module's name by its id, as people read it; undefined for one the page does not know. */
  moduleName: (id: string | null) => string | undefined;
}

/**
 * Whether the box keeps the model: the detector it runs or that `detection.model` names (until the
 * AI host loads it), a module's model in use, or an optional one used when needed.
 */
const keptInUse = (model: ModelCard) =>
  model.inUse ||
  model.notLoadedByAiHost ||
  model.usage === 'in_use' ||
  model.usage === 'when_needed';

const RowActions = createContext<ModelRowActions | null>(null);

function useRowActions(): ModelRowActions {
  const actions = useContext(RowActions);
  if (actions === null) throw new Error('a model row outside its library');
  return actions;
}

/** A model's action key in the library's shared busy and refusal state. */
const actionKey = (model: ModelCard, key: string) => `${key}:${model.name}`;

/**
 * The library's actions in flight: for each model the one it waits for (an action's answer, then
 * the library's next read showing its new state, so a button never flickers back between the two),
 * the refusals on its buttons, and the uploads under way.
 */
function useModelActionState(
  models: readonly ModelCard[],
  onChanged: () => void,
  moduleName: ModelRowActions['moduleName'],
): {
  act: ModelRowActions['act'];
  upload: ModelRowActions['upload'];
  busyOn: ModelRowActions['busyOn'];
  failureOf: ModelRowActions['failureOf'];
  announcer: ReactNode;
} {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [busy, setBusy] = useState<
    Readonly<Record<string, { key: string; from: ModelCard['state'] }>>
  >({});
  // A model whose state moved on: what it waited for has come.
  const arrived = Object.keys(busy).filter(
    (name) => models.find((model) => model.name === name)?.state !== busy[name]?.from,
  );
  if (arrived.length > 0) {
    setBusy((now) =>
      Object.fromEntries(Object.entries(now).filter(([name]) => !arrived.includes(name))),
    );
  }
  const uploads = useRef(new Map<string, AbortController>());
  useEffect(() => {
    const running = uploads.current;
    return () => {
      for (const controller of running.values()) controller.abort();
    };
  }, []);
  const settle = (model: ModelCard) => {
    setBusy((now) =>
      Object.fromEntries(Object.entries(now).filter(([name]) => name !== model.name)),
    );
  };
  const act: ModelRowActions['act'] = (model, key, label, run) => {
    setBusy((now) => ({ ...now, [model.name]: { key, from: model.state } }));
    return run().then(
      () => {
        failures.succeed(actionKey(model, key));
        // A removal leaves the state it is in until the next read: nothing to wait for on its button.
        if (key === 'remove') settle(model);
        onChanged();
      },
      (error: unknown) => {
        failures.fail(actionKey(model, key), label, modelReason(t, error, moduleName));
        settle(model);
        onChanged();
      },
    );
  };
  const upload: ModelRowActions['upload'] = (model, file) => {
    const label = t('modelLibrary.uploadToInstall');
    // Checked before a byte goes: the server takes no larger file.
    if (file.size > MODEL_MAX_FILE_BYTES) {
      failures.fail(actionKey(model, 'install'), label, t('modelLibrary.reasonTooLarge'));
      return;
    }
    const controller = new AbortController();
    uploads.current.set(model.name, controller);
    void act(model, 'install', label, () =>
      api.uploadModel(model.name, file, undefined, controller.signal),
    ).finally(() => {
      if (uploads.current.get(model.name) === controller) uploads.current.delete(model.name);
    });
  };
  return {
    act,
    upload,
    busyOn: (model, key) => busy[model.name]?.key === key,
    failureOf: (model, key) => failures.of(actionKey(model, key)),
    announcer: failures.announcer,
  };
}

/**
 * A row's main action, in its row: Install, Upload the file to install, the install's progress on
 * its disabled button with Stop beside it, Test and add, or Use this model. Its busy state and its
 * refusal stay on its own button (README rule 23), kept by the library (`useModelActionState`).
 */
function ModelActions({ model }: { model: ModelCard }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { onUse, onTest, chosenNotLoaded, act, upload: send, busyOn, failureOf } = useRowActions();
  const upload = useFilePicker('.onnx', (file) => {
    send(model, file);
  });
  const percent =
    model.done === null || model.size === 0 ? 0 : Math.floor((model.done * 100) / model.size);
  const detector = model.task === 'detect';
  const offersUse =
    // The chosen one never offers it; the one running does while another is chosen, to go back.
    (model.offered && !model.notLoadedByAiHost && (!model.inUse || chosenNotLoaded) && detector) ||
    (!detector && model.choice !== null);
  const acts =
    model.state === 'not_installed' ||
    model.state === 'downloading' ||
    model.state === 'unconfirmed' ||
    offersUse;
  if (!acts) return null;

  return (
    <div className={styles.actions}>
      {model.state === 'not_installed' && model.downloadable && (
        <Button
          type="button"
          busy={busyOn(model, 'install')}
          saveFailure={failureOf(model, 'install')}
          onClick={() =>
            void act(model, 'install', t('modelLibrary.install'), () =>
              api.downloadModel(model.name),
            )
          }
        >
          {t('modelLibrary.install')}
        </Button>
      )}
      {model.state === 'not_installed' && !model.downloadable && (
        <>
          {upload.picker}
          <Button
            type="button"
            busy={busyOn(model, 'install')}
            saveFailure={failureOf(model, 'install')}
            onClick={upload.open}
          >
            {t('modelLibrary.uploadToInstall')}
          </Button>
        </>
      )}
      {model.state === 'downloading' && (
        <>
          {/* The figure on the button, "Installing" once, in the row's state: named in full. */}
          <Button
            type="button"
            disabled
            aria-busy
            aria-label={t('modelLibrary.installing', { percent })}
          >
            {t('modelLibrary.installingFigure', { percent })}
          </Button>
          <Button
            type="button"
            variant="text"
            busy={busyOn(model, 'stop')}
            saveFailure={failureOf(model, 'stop')}
            onClick={() =>
              void act(model, 'stop', t('modelLibrary.stop'), () =>
                api.stopModelDownload(model.name),
              )
            }
          >
            {t('modelLibrary.stop')}
          </Button>
        </>
      )}
      {model.state === 'unconfirmed' && (
        <Button
          type="button"
          onClick={() => {
            onTest(model);
          }}
        >
          {t('modelLibrary.testAndAdd')}
        </Button>
      )}
      {offersUse && (
        <Button
          type="button"
          onClick={() => {
            onUse(model);
          }}
        >
          {t('modelLibrary.use')}
        </Button>
      )}
    </div>
  );
}

/**
 * A set's one action, in its row: Install both (or Install the missing part), the install's progress
 * with Stop beside it, and one "Use this model", disabled until every model of the set is installed,
 * its reason under it. Each model's busy state and refusal are the library's, as a lone model's.
 */
function SetActions({ row }: { row: ModelSetRow }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { onUse, act, upload: send, busyOn, failureOf } = useRowActions();
  const hint = useId();
  const facts = setFacts(row.models);
  const downloadable = facts.missing.filter((model) => model.downloadable);
  const uploadable = facts.missing.find((model) => !model.downloadable) ?? null;
  const upload = useFilePicker('.onnx', (file) => {
    if (uploadable) send(uploadable, file);
  });
  const total = facts.downloading.reduce((sum, model) => sum + model.size, 0);
  const done = facts.downloading.reduce((sum, model) => sum + (model.done ?? 0), 0);
  const percent = total === 0 ? 0 : Math.floor((done * 100) / total);
  const installLabel =
    facts.missing.length === row.models.length
      ? t('modelLibrary.installSet')
      : t('modelLibrary.installMissing');
  const offersUse = facts.usage !== 'in_use';
  const chooser = row.set.complete ? facts.chooser : null;
  if (facts.missing.length === 0 && facts.downloading.length === 0 && !offersUse) return null;

  return (
    <div className={styles.actions}>
      {downloadable.length > 0 && (
        <Button
          type="button"
          busy={downloadable.some((model) => busyOn(model, 'install'))}
          saveFailure={
            downloadable.map((model) => failureOf(model, 'install')).find(Boolean) ?? null
          }
          onClick={() => {
            for (const model of downloadable) {
              void act(model, 'install', installLabel, () => api.downloadModel(model.name));
            }
          }}
        >
          {installLabel}
        </Button>
      )}
      {downloadable.length === 0 && uploadable !== null && (
        <>
          {upload.picker}
          <Button
            type="button"
            busy={busyOn(uploadable, 'install')}
            saveFailure={failureOf(uploadable, 'install')}
            onClick={upload.open}
          >
            {t('modelLibrary.uploadToInstall')}
          </Button>
        </>
      )}
      {facts.downloading.length > 0 && (
        <>
          <Button
            type="button"
            disabled
            aria-busy
            aria-label={t('modelLibrary.installing', { percent })}
          >
            {t('modelLibrary.installingFigure', { percent })}
          </Button>
          <Button
            type="button"
            variant="text"
            busy={facts.downloading.some((model) => busyOn(model, 'stop'))}
            saveFailure={
              facts.downloading.map((model) => failureOf(model, 'stop')).find(Boolean) ?? null
            }
            onClick={() => {
              for (const model of facts.downloading) {
                void act(model, 'stop', t('modelLibrary.stop'), () =>
                  api.stopModelDownload(model.name),
                );
              }
            }}
          >
            {t('modelLibrary.stop')}
          </Button>
        </>
      )}
      {offersUse && (
        <Button
          type="button"
          disabled={chooser === null}
          aria-describedby={chooser === null ? hint : undefined}
          onClick={() => {
            if (chooser !== null) onUse(chooser);
          }}
        >
          {t('modelLibrary.use')}
        </Button>
      )}
      {offersUse && chooser === null && (
        <span id={hint} className={styles.muted}>
          {needWords(t, setNeeds(row))}
        </span>
      )}
    </div>
  );
}

/**
 * What a row opens onto: what the model does, its version and output format, its licence (often a
 * sentence), its speed on this box while the cameras use it, the AI host's refusal in a sentence,
 * and Remove, which asks first.
 */
function ModelDetails({ model }: { model: ModelCard }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { act, failureOf, moduleName } = useRowActions();
  const own = useModuleWords(model.module === null ? [] : [model.module]);
  // Not the size, always in the row. The version and format are here whole, in either form: the
  // wide row's muted line may end in an ellipsis where its column is narrow.
  const facts = [
    { key: 'does', label: t('modelLibrary.does'), value: taskWords(t, model.task, own) },
    { key: 'version', label: t('modelLibrary.version'), value: model.version },
    ...(knownFormatWords(t, model.family) === null
      ? []
      : [{ key: 'format', label: t('modelLibrary.format'), value: formatWords(t, model.family) }]),
    {
      key: 'licence',
      label: t('modelLibrary.licence'),
      value: model.licence === 'not recorded' ? t('modelLibrary.notRecorded') : model.licence,
    },
    ...(model.task === 'detect' && model.inUse
      ? [
          {
            key: 'speed',
            label: t('modelLibrary.speed'),
            value:
              model.inferenceMs === null
                ? t('modelLibrary.notMeasured')
                : t('modelLibrary.speedValue', { ms: Math.round(model.inferenceMs) }),
          },
        ]
      : []),
  ];
  // A model in use stays (the box refuses its removal): its Remove is off and says who uses it.
  const removable = model.state === 'installed' || model.state === 'unconfirmed';
  const kept = keptInUse(model);
  const whyKept = kept ? inUseWords(t, model.module, moduleName) : undefined;
  return (
    <div className={styles.details}>
      <KeyValueList items={facts} />
      {model.notTakenByAiHost && <Callout tone="warning">{t('modelLibrary.notTaken')}</Callout>}
      {removable && (
        <div>
          <ConfirmAction
            label={t('modelLibrary.remove')}
            title={t('modelLibrary.removeTitle', { model: model.name })}
            confirmLabel={t('modelLibrary.remove')}
            disabled={kept}
            disabledReason={whyKept}
            destructive
            saveFailure={failureOf(model, 'remove')}
            onConfirm={() =>
              act(model, 'remove', t('modelLibrary.remove'), () => api.removeModel(model.name))
            }
          >
            {t('modelLibrary.removeBody')}
          </ConfirmAction>
        </div>
      )}
    </div>
  );
}

/**
 * The name, whole: it wraps rather than be cut, as two models' names may differ only at their
 * ends ("siglip2-b16-224-image", "siglip2-b16-224-text"); its version and output format muted under it.
 */
function NameCell({ model }: { model: ModelCard }) {
  const { t } = useTranslation('core');
  return <CellStack value={<span>{model.name}</span>} detail={versionFamily(t, model)} whole />;
}

/**
 * A row stacked in the list's one column, where five columns have no room (a phone, or the page
 * beside the settings menu on a tablet). This is the stacked `Table` (components.md), not the
 * Cameras page's phone cards: the name, whole, with its use (and Not tested yet as its warning
 * Badge), its state and size on a muted line, then its main action. The version and output format
 * wait in its details.
 */
function StackedCell({ model }: { model: ModelCard }) {
  const { t } = useTranslation('core');
  const untested = model.state === 'unconfirmed';
  return (
    <div className={styles.stackedCell}>
      <span className={styles.stackedHead}>
        <span className={styles.stackedName}>{model.name}</span>
        {usageBadge(t, model)}
        {untested && untestedBadge(t)}
      </span>
      <span className={styles.muted}>
        {untested
          ? formatBytes(model.size)
          : t('modelLibrary.stateSize', {
              state: stateWords(t, model),
              size: formatBytes(model.size),
            })}
      </span>
      {model.notTakenByAiHost && (
        <StatusText tone="warning">{t('modelLibrary.notLoaded')}</StatusText>
      )}
      <ModelActions model={model} />
    </div>
  );
}

/** A set's models, joined by the bracket under its title (`titleId`): each by its name, whole, its state and version muted under it. */
function SetModels({ row, titleId }: { row: ModelSetRow; titleId: string }) {
  const { t } = useTranslation('core');
  return (
    <BracketGroup titleId={titleId}>
      {row.models.map((model) => (
        <CellStack
          key={model.name}
          value={<span>{model.name}</span>}
          detail={t('modelLibrary.setModelLine', {
            state: stateWords(t, model),
            version: model.version,
          })}
          whole
        />
      ))}
    </BracketGroup>
  );
}

/** A set's name cell: its one title, its models under it in the bracket. */
function SetNameCell({ row }: { row: ModelSetRow }) {
  const title = useId();
  return (
    <span className={styles.setCell}>
      <span id={title} className={styles.setTitle}>
        {row.set.label}
      </span>
      <SetModels row={row} titleId={title} />
    </span>
  );
}

/** A set's state as a whole, Not loaded under it when the AI host did not keep one of its models. */
function SetStateCell({ row }: { row: ModelSetRow }) {
  const { t } = useTranslation('core');
  return (
    <CellStack
      value={setStateWords(t, setFacts(row.models))}
      detail={
        row.models.some((model) => model.notTakenByAiHost) ? (
          <StatusText tone="warning">{t('modelLibrary.notLoaded')}</StatusText>
        ) : undefined
      }
    />
  );
}

/** A set stacked in the list's one column: its title and use, its state and one size, its models in the bracket, its action. */
function StackedSetCell({ row }: { row: ModelSetRow }) {
  const { t } = useTranslation('core');
  const facts = setFacts(row.models);
  const title = useId();
  return (
    <div className={styles.stackedCell}>
      <span className={styles.stackedHead}>
        <span id={title} className={styles.stackedName}>
          {row.set.label}
        </span>
        {usageWords(t, facts.usage)}
      </span>
      <span className={styles.muted}>
        {t('modelLibrary.stateSize', {
          state: setStateWords(t, facts),
          size: formatBytes(facts.size),
        })}
      </span>
      <SetModels row={row} titleId={title} />
      {row.models.some((model) => model.notTakenByAiHost) && (
        <StatusText tone="warning">{t('modelLibrary.notLoaded')}</StatusText>
      )}
      <SetActions row={row} />
    </div>
  );
}

/** What a set's row opens onto: each of its models' details under its name, Remove among them. */
function SetDetails({ row }: { row: ModelSetRow }) {
  const id = useId();
  return (
    <div className={styles.setDetails}>
      {row.models.map((model, index) => (
        // Each model's part, named by its name on screen: its Remove is that model's.
        <div
          key={model.name}
          role="group"
          aria-labelledby={`${id}-${String(index)}`}
          className={styles.setModel}
        >
          <span id={`${id}-${String(index)}`} className={styles.setTitle}>
            {model.name}
          </span>
          <ModelDetails model={model} />
        </div>
      ))}
    </div>
  );
}

/** The columns' widths in px (a table's widths follow the view, so they are not tokens). */
const NAME_MIN = 120;
const USE_WIDTH = 120;
const STATE_WIDTH = 104;
const SIZE_WIDTH = 80;
/** Room for "Upload the file to install", or "Installing, 45%" with Stop beside it. */
const ACTION_WIDTH = 200;
/** The chevron's button and its gap (Table's `CHEVRON_SPACE`). */
const CHEVRON = 48;
/** Narrower than this, the five columns would scroll sideways: each row stacks in one column. */
const MODEL_LIST_MIN = CHEVRON + NAME_MIN + USE_WIDTH + STATE_WIDTH + SIZE_WIDTH + ACTION_WIDTH;

/** The library's columns: name, use, state, size and the main action; or one stacked column. A set is one row. */
function modelColumns(t: T, stacked: boolean): TableColumn<LibraryRow>[] {
  if (stacked) {
    return [
      {
        key: 'name',
        header: t('modelLibrary.columnModel'),
        render: (row) => (isSet(row) ? <StackedSetCell row={row} /> : <StackedCell model={row} />),
      },
    ];
  }
  return [
    {
      key: 'name',
      header: t('modelLibrary.columnModel'),
      minWidth: NAME_MIN,
      render: (row) => (isSet(row) ? <SetNameCell row={row} /> : <NameCell model={row} />),
    },
    {
      key: 'use',
      header: t('modelLibrary.columnUse'),
      width: USE_WIDTH,
      render: (row) =>
        isSet(row) ? usageWords(t, setFacts(row.models).usage) : usageBadge(t, row),
    },
    {
      key: 'state',
      header: t('modelLibrary.columnState'),
      width: STATE_WIDTH,
      render: (row) => (isSet(row) ? <SetStateCell row={row} /> : <StateCell model={row} />),
    },
    {
      key: 'size',
      header: t('modelLibrary.size'),
      width: SIZE_WIDTH,
      render: (row) => formatBytes(isSet(row) ? setFacts(row.models).size : row.size),
    },
    {
      key: 'action',
      header: t('modelLibrary.columnAction'),
      hideHeader: true,
      width: ACTION_WIDTH,
      render: (row) => (isSet(row) ? <SetActions row={row} /> : <ModelActions model={row} />),
    },
  ];
}

/**
 * Whether the box `ref` is given is narrower than `limit` (measured, so the page beside the
 * settings menu counts, not the window); false until measured.
 */
function useNarrowerThan(limit: number) {
  const [element, setElement] = useState<HTMLElement | null>(null);
  const [narrow, setNarrow] = useState(false);
  useEffect(() => {
    if (!element || typeof ResizeObserver === 'undefined') return;
    const measure = () => {
      const width = element.clientWidth;
      setNarrow(width > 0 && width < limit);
    };
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, [element, limit]);
  return [setElement, narrow] as const;
}

export { testSize, toBgr };

async function pictureRows(
  file: File,
): Promise<{ url: string; width: number; height: number; bgr: Uint8Array<ArrayBuffer> }> {
  const bitmap = await createImageBitmap(file);
  const { width, height } = testSize(bitmap.width, bitmap.height);
  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  const context = canvas.getContext('2d');
  if (!context) throw new Error('no canvas');
  context.drawImage(bitmap, 0, 0, width, height);
  bitmap.close();
  const rgba = context.getImageData(0, 0, width, height).data;
  return {
    url: canvas.toDataURL('image/jpeg', 0.85),
    width,
    height,
    bgr: toBgr(rgba, width, height),
  };
}

/** Waits, or less when the signal says to stop. */
const wait = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    const timer = setTimeout(resolve, ms);
    signal.addEventListener(
      'abort',
      () => {
        clearTimeout(timer);
        resolve();
      },
      { once: true },
    );
  });

/** The server did not get the file of a link: why, as the library's code. */
class LinkFailed extends Error {
  constructor(readonly reason: string | null) {
    super('The link was not fetched');
  }
}

/** How many reads in a row may fail before a link's download is given up: one lost answer is not its end. */
const LINK_READS_LOST = 3;

/** Add a custom model: its name, its output format and its file; then a test on a picture; then the confirmation. */
function CustomModelDialog({
  families,
  testing,
  onClose,
  onChanged,
}: {
  families: readonly string[];
  /** A custom model uploaded before, waiting for its test: the dialog opens at the test. */
  testing: ModelCard | null;
  onClose: () => void;
  onChanged: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [name, setName] = useState('');
  const [family, setFamily] = useState(families[0] ?? '');
  const [from, setFrom] = useState<'file' | 'link'>('file');
  const [file, setFile] = useState<File | null>(null);
  const [link, setLink] = useState('');
  /** The share of a link's file that has come; null while its size is not known. */
  const [percent, setPercent] = useState<number | null>(null);
  const [uploaded, setUploaded] = useState<string | null>(testing?.name ?? null);
  const [busy, setBusy] = useState<'upload' | 'test' | 'confirm' | 'discard' | null>(null);
  const [result, setResult] = useState<{ url: string; test: ModelTest } | null>(null);
  // Closing the dialog stops an upload or a download on its way.
  const aborts = useRef<AbortController | null>(null);
  useEffect(
    () => () => {
      aborts.current?.abort();
    },
    [],
  );
  const pick = useFilePicker('.onnx', setFile);
  const picture = useFilePicker('image/*', (chosen) => {
    if (uploaded === null) return;
    setBusy('test');
    pictureRows(chosen)
      .then(async (rows) => {
        const test = await api.testModel(uploaded, rows.width, rows.height, rows.bgr);
        failures.succeed('test');
        setResult({ url: rows.url, test });
      })
      .catch((error: unknown) => {
        failures.fail(
          'test',
          t('modelLibrary.choosePicture'),
          error instanceof ApiError ? modelReason(t, error) : t('modelLibrary.pictureUnreadable'),
        );
      })
      .finally(() => {
        setBusy(null);
      });
  });
  const run = (
    key: 'upload' | 'confirm' | 'discard',
    label: string,
    action: () => Promise<unknown>,
    after: () => void,
  ) => {
    setBusy(key);
    action().then(
      () => {
        setBusy(null);
        failures.succeed(key);
        onChanged();
        after();
      },
      (error: unknown) => {
        setBusy(null);
        failures.fail(
          key,
          label,
          error instanceof LinkFailed
            ? (reasonWords(t, error.reason ?? undefined) ?? t('modelLibrary.reasonNoAnswer'))
            : modelReason(t, error),
        );
      },
    );
  };

  /** Fetches the link and waits until the server has the file, or says why it has not. */
  const fetchLink = async (chosen: string, signal: AbortSignal) => {
    await api.linkModel(chosen, { url: link.trim(), family });
    // The server goes on by itself, so whichever way the reads end early, it is told to stop. It may
    // have ended meanwhile, which is no failure.
    const stop = () => api.stopModelLink(chosen).catch(() => undefined);
    let lost = 0;
    while (!signal.aborted) {
      const now = await api.getModelLink(chosen).catch((error: unknown) => error);
      if (isModelLinkProgress(now)) {
        lost = 0;
        if (now.state === 'done') return;
        if (now.state === 'failed') throw new LinkFailed(now.reason);
        setPercent(now.total === null ? null : Math.floor((now.done / now.total) * 100));
      } else if (++lost >= LINK_READS_LOST) {
        await stop();
        throw now;
      }
      await wait(MODEL_LIBRARY_FAST_MS, signal);
    }
    await stop();
  };

  const figure = busy === 'upload' ? percent : null;
  const title =
    uploaded === null ? t('modelLibrary.add') : t('modelLibrary.testTitle', { model: uploaded });
  return (
    <Modal title={title} onClose={onClose}>
      {uploaded === null ? (
        <SavingFields busy={busy === 'upload'}>
          <Groups>
            <Group>
              <TextInput
                label={t('modelLibrary.name')}
                labelAfter={
                  <InfoTip about={t('modelLibrary.name')}>{t('modelLibrary.nameHint')}</InfoTip>
                }
                value={name}
                onChange={(event) => {
                  setName(event.target.value);
                }}
              />
            </Group>
            <Group label={t('modelLibrary.format')}>
              {/* Two to four choices in a track; more go in a list (components.md). */}
              {families.length <= 4 ? (
                <SegmentedControl
                  label={t('modelLibrary.format')}
                  options={families.map((value) => ({
                    value,
                    label: formatWords(t, value),
                  }))}
                  value={family}
                  onChange={setFamily}
                />
              ) : (
                <Select
                  label={t('modelLibrary.format')}
                  hideLabel
                  options={families.map((value) => ({ value, label: formatWords(t, value) }))}
                  value={family}
                  onChange={(event) => {
                    setFamily(event.target.value);
                  }}
                />
              )}
            </Group>
            <Group label={t('modelLibrary.file')}>
              <SegmentedControl
                label={t('modelLibrary.file')}
                options={[
                  {
                    value: 'file',
                    label: t('modelLibrary.fromFile'),
                  },
                  {
                    value: 'link',
                    label: t('modelLibrary.fromLink'),
                  },
                ]}
                value={from}
                onChange={setFrom}
              />
              {from === 'link' ? (
                <TextInput
                  label={t('modelLibrary.link')}
                  labelAfter={
                    <InfoTip about={t('modelLibrary.link')}>{t('modelLibrary.linkHint')}</InfoTip>
                  }
                  type="url"
                  value={link}
                  onChange={(event) => {
                    setLink(event.target.value);
                  }}
                />
              ) : (
                <div className={styles.fileRow}>
                  {pick.picker}
                  <Button type="button" onClick={pick.open}>
                    {t('modelLibrary.chooseFile')}
                  </Button>
                  {file && (
                    <span className={styles.hint}>
                      {t('modelLibrary.chosen', { size: formatBytes(file.size) })}
                    </span>
                  )}
                </div>
              )}
            </Group>
          </Groups>
        </SavingFields>
      ) : (
        <div className={styles.form}>
          <p className={styles.hint}>{t('modelLibrary.testHint')}</p>
          {picture.picker}
          <div>
            <Button
              type="button"
              busy={busy === 'test'}
              saveFailure={failures.of('test')}
              onClick={picture.open}
            >
              {t('modelLibrary.choosePicture')}
            </Button>
          </div>
          {result && (
            <figure className={styles.result}>
              <div className={styles.picture}>
                <img src={result.url} alt="" />
                {result.test.detections.map((found, index) => (
                  <span
                    key={index}
                    className={styles.box}
                    style={{
                      left: `${String(found.x * 100)}%`,
                      top: `${String(found.y * 100)}%`,
                      width: `${String(found.width * 100)}%`,
                      height: `${String(found.height * 100)}%`,
                    }}
                  >
                    <span className={styles.boxLabel}>
                      {t('modelLibrary.foundBox', {
                        label: found.subLabel ?? found.label,
                        percent: Math.round(found.score * 100),
                      })}
                    </span>
                  </span>
                ))}
              </div>
              <figcaption className={styles.hint}>
                {t('modelLibrary.found', {
                  count: result.test.detections.length,
                  ms: Math.round(result.test.inferenceMs),
                })}
              </figcaption>
            </figure>
          )}
        </div>
      )}
      <ModalActions>
        {/* Keyed: the next step's buttons are others, so the focus of a pressed Download is not Add to the library's. */}
        {uploaded === null ? (
          <Fragment key="fetch">
            <Button type="button" block onClick={onClose}>
              {t('modelLibrary.cancel')}
            </Button>
            <Button
              type="button"
              variant="primary"
              block
              disabled={
                (from === 'file' ? file === null : link.trim() === '') ||
                name.trim() === '' ||
                figure !== null
              }
              // The figure stands instead of the spinner, which would cover it.
              busy={busy === 'upload' && figure === null}
              aria-busy={busy === 'upload'}
              aria-label={
                figure === null
                  ? undefined
                  : t('modelLibrary.downloadingFigure', { percent: figure })
              }
              saveFailure={failures.of('upload')}
              onClick={() => {
                const chosen = name.trim();
                if (from === 'link') {
                  const controller = new AbortController();
                  aborts.current = controller;
                  setPercent(null);
                  run(
                    'upload',
                    t('modelLibrary.download'),
                    () => fetchLink(chosen, controller.signal),
                    () => {
                      setUploaded(chosen);
                    },
                  );
                  return;
                }
                if (file === null) return;
                if (file.size > MODEL_MAX_FILE_BYTES) {
                  failures.fail(
                    'upload',
                    t('modelLibrary.upload'),
                    t('modelLibrary.reasonTooLarge'),
                  );
                  return;
                }
                setPercent(null);
                const controller = new AbortController();
                aborts.current = controller;
                run(
                  'upload',
                  t('modelLibrary.upload'),
                  () => api.uploadModel(chosen, file, family, controller.signal),
                  () => {
                    setUploaded(chosen);
                  },
                );
              }}
            >
              {figure !== null
                ? t('modelLibrary.installingFigure', { percent: figure })
                : from === 'file'
                  ? t('modelLibrary.upload')
                  : t('modelLibrary.download')}
            </Button>
          </Fragment>
        ) : (
          <Fragment key="test">
            <Button
              type="button"
              block
              busy={busy === 'discard'}
              saveFailure={failures.of('discard')}
              onClick={() => {
                run('discard', t('modelLibrary.discard'), () => api.removeModel(uploaded), onClose);
              }}
            >
              {t('modelLibrary.discard')}
            </Button>
            <Button
              type="button"
              variant="primary"
              block
              disabled={result === null}
              busy={busy === 'confirm'}
              saveFailure={failures.of('confirm')}
              onClick={() => {
                run(
                  'confirm',
                  t('modelLibrary.confirm'),
                  () => api.confirmModel(uploaded),
                  onClose,
                );
              }}
            >
              {t('modelLibrary.confirm')}
            </Button>
          </Fragment>
        )}
      </ModalActions>
      {failures.announcer}
    </Modal>
  );
}

/**
 * The model library on Settings › Intelligence: a compact list, a table
 * row per model, grouped by what
 * the models are for, Detection then each module that is on under its own name. A row
 * says its name, version and output format, its use, its state, its size and its main action; it
 * opens onto what it does, its licence, its speed and Remove. Never a file name. A model is installed
 * from its row, or its file uploaded when it has no download; the one the cameras use is chosen here
 * (`detection.model`), after one confirmation. "Add a custom model" takes one from a file or a
 * link, tests it on a picture, then adds it.
 */
/** A group's model families, space-separated, as `data-model-families` holds them for a link to land on. */
const familiesOf = (models: readonly ModelCard[]) =>
  [...new Set(models.map((model) => model.family))].join(' ');

/**
 * Once the library is read (`ready`): scrolls to the group listing a model of `family`
 * (`data-model-families`) and focuses its heading, as a camera panel lands on a module's block.
 * Once per family asked: later renders leave the scroll alone. A family no group lists (its module
 * is off) leaves the page at its top.
 */
function useLandOnFamily(family: string | null, ready: boolean) {
  const landed = useRef<string | null>(null);
  useEffect(() => {
    if (family === null || !ready || landed.current === family) return;
    const group = document.querySelector(`[data-model-families~="${CSS.escape(family)}"]`);
    const heading = group?.querySelector('h3');
    if (!heading) return;
    landed.current = family;
    if (!heading.hasAttribute('tabindex')) heading.setAttribute('tabindex', '-1');
    // jsdom has no scrollIntoView.
    if (typeof heading.scrollIntoView === 'function') heading.scrollIntoView({ block: 'start' });
    heading.focus({ preventScroll: true });
  });
}

export function ModelLibrarySection({
  scope,
  detector = true,
  family = null,
}: {
  scope: SettingsScope;
  /**
   * The model family to land on (`#/settings/intelligence/models/<family>`, where a missing model
   * sends): once its group is drawn, it is scrolled to and its heading takes the focus.
   */
  family?: string | null;
  /**
   * The detector's row (its models, "Add a custom model"): drawn while detection is on. Off, only
   * the modules' models show, so a module that needs models can get them.
   */
  detector?: boolean;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { library, failure, refresh } = useModelLibrary();
  const switchFailures = useSaveFailures();
  const reindex = useReindexState({ stale: true });
  // The reindex a switch queues after its save, while the box answers: the dialog stays, its button busy.
  const [reindexing, setReindexing] = useState(false);
  // A group's Retry of a reindex not started, while the box answers.
  const [retrying, setRetrying] = useState<string | null>(null);
  const reindexFailures = useSaveFailures();
  // Said once to a screen reader: a reindex started, ended, or (on its button) was refused; never its percent.
  const [said, setSaid] = useState('');
  const goingModules = [
    ...new Set(
      reindex.runs
        .filter((run) => run.state === 'queued' || run.state === 'running')
        .map((run) => run.module),
    ),
  ]
    .sort()
    .join(',');
  const [wasGoing, setWasGoing] = useState(goingModules);
  if (wasGoing !== goingModules) {
    const before = wasGoing === '' ? [] : wasGoing.split(',');
    const now = goingModules === '' ? [] : goingModules.split(',');
    setWasGoing(goingModules);
    if (now.some((module) => !before.includes(module))) setSaid(t('modelLibrary.reindexStarted'));
    else if (before.some((module) => !now.includes(module))) setSaid(t('modelLibrary.reindexDone'));
  }
  // The setting being saved after its confirmation: the dialog stays open, its button busy, until the box answers.
  const [switching, setSwitching] = useState<string | null>(null);
  const [seenPending, setSeenPending] = useState(false);
  const [answer, setAnswer] = useState<{
    saved: boolean;
    reason: string;
    path: string;
    /** The module whose kept footage is reindexed once the switch is saved; null for none. */
    reindex: string | null;
  } | null>(null);
  const modules = useModules();
  const on = modulesOn(modules);
  // A module's set switch reindexes its kept footage: where the module's footage can be analysed again.
  const reindexes = (module: string | null) =>
    module !== null && reindexModules(modules).some((one) => one.id === module);
  const [asking, setAsking] = useState<Choosing | null>(null);
  const [adding, setAdding] = useState<ModelCard | 'new' | null>(null);
  // Confirmed: the choice is written as soon as its edit is in the layer.
  const saveModel = useRef(false);
  useEffect(() => {
    if (!saveModel.current || switching === null || scope.draft[switching] === undefined) return;
    saveModel.current = false;
    scope.save([switching]);
  });
  // The save's answer, seen as its pending ends: on success the dialog closes and the cards are read
  // again; on a refusal it stays, the reason on its button, and the choice is let go.
  if (switching !== null && scope.pending && !seenPending) setSeenPending(true);
  if (switching !== null && !scope.pending && seenPending) {
    setSeenPending(false);
    setSwitching(null);
    const saved = scope.draft[switching] === undefined;
    const then = asking !== null && reindexes(asking.module) ? asking.module : null;
    if (saved && then === null) setAsking(null);
    // The dialog stays busy from the save to the reindex's answer.
    if (saved && then !== null) setReindexing(true);
    const notice = scope.notice?.kind === 'failure' ? scope.notice.text : null;
    setAnswer({
      saved,
      path: switching,
      reason: scope.errors[switching] ?? notice ?? t('modelLibrary.reasonNotRun'),
      reindex: then,
    });
  }
  useEffect(() => {
    if (answer === null) return;
    const label =
      answer.path === MODEL_PATH
        ? t('modelLibrary.switchConfirm')
        : answer.reindex !== null
          ? t('modelLibrary.switchAndReindex')
          : t('modelLibrary.chooseConfirm');
    if (answer.saved) {
      switchFailures.succeed('switch');
      refresh();
      if (answer.reindex !== null) reindexAfterSwitch(answer.reindex, label);
    } else {
      switchFailures.fail('switch', label, answer.reason);
      scope.discard([answer.path]);
    }
    // Once per answer.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [answer]);
  /**
   * Then each camera over its own stale hours, through the re-index's own queue and pace. A refusal
   * stays on the dialog's button; the choice is saved, so its retry asks for the reindex alone.
   */
  function reindexAfterSwitch(module: string, label: string) {
    api.startStaleReindex(module).then(
      () => {
        setReindexing(false);
        setAsking(null);
        reindex.refresh();
      },
      (error: unknown) => {
        setReindexing(false);
        switchFailures.fail('switch', label, modelReason(t, error));
        reindex.refresh();
      },
    );
  }
  /** A group's Retry: the reindex of a module whose older hours were not started. */
  function retryReindex(module: string) {
    setRetrying(module);
    reindexFailures.succeed(module);
    api.startStaleReindex(module).then(
      () => {
        setRetrying(null);
        reindex.refresh();
      },
      (error: unknown) => {
        setRetrying(null);
        reindexFailures.fail(module, t('modelLibrary.retry'), modelReason(t, error));
      },
    );
  }
  const inForce = choiceText(current(scope, MODEL_PATH));
  // What the cards say is in use is what is saved: a choice not yet written is not.
  const models = library?.models ?? [];
  // The detector's models are the setting's choices; a module's show under its name while it is on.
  const detectors = models.filter((model) => model.task === 'detect');
  const byModule = modules
    .filter((module) => module.id !== DETECTION && on.has(module.id))
    .map((module) => ({
      module,
      models: models.filter((model) => model.task !== 'detect' && model.module === module.id),
    }))
    .filter((group) => group.models.length > 0);
  const own = useModuleWords(byModule.map((group) => group.module.id));
  useLandOnFamily(family, library !== null);
  const ask = useCallback((model: ModelCard) => {
    setAsking(
      model.task !== 'detect' && model.choice !== null
        ? {
            path: model.choice.setting,
            value: model.choice.value,
            label: model.choice.label,
            module: model.module,
          }
        : { path: MODEL_PATH, value: model.name, label: model.name, module: null },
    );
  }, []);
  const moduleName = (id: string | null) => modules.find((module) => module.id === id)?.name;
  const actions = useModelActionState(models, refresh, moduleName);
  const phone = useMediaQuery(PHONE_QUERY);
  const [measureRoom, narrow] = useNarrowerThan(MODEL_LIST_MIN);
  const stacked = phone || narrow;
  const columns = useMemo(() => modelColumns(t, stacked), [t, stacked]);
  // The rows' controls share the library's actions in flight: a row drawn again keeps them.
  const rowActions: ModelRowActions = {
    onChanged: refresh,
    onUse: ask,
    onTest: setAdding,
    chosenNotLoaded: models.some((model) => model.notLoadedByAiHost),
    stacked,
    act: actions.act,
    upload: actions.upload,
    busyOn: actions.busyOn,
    failureOf: actions.failureOf,
    moduleName,
  };
  // One row open at a time, in any group: what a model does, its licence, Remove.
  const [openRow, setOpenRow] = useState<string | null>(null);
  const toggleRow = useCallback((name: string) => {
    setOpenRow((was) => (was === name ? null : name));
  }, []);
  const expansion = {
    openKey: openRow,
    onToggle: toggleRow,
    label: (row: LibraryRow) => (isSet(row) ? row.set.label : row.name),
    render: (row: LibraryRow) =>
      isSet(row) ? <SetDetails row={row} /> : <ModelDetails model={row} />,
  };
  // `detection.model` is titled by the Object detection heading: its mark and reset go there.
  // The heading is the setting's title, in the core's words: the search index names it the same.
  const detectionName = t('modelLibrary.detection');
  const modelCaption = caption(scope, 'global', MODEL_PATH, detectionName);
  const list = (label: string, models: readonly ModelCard[]) => (
    <Table
      label={label}
      columns={columns}
      rows={libraryRows(models)}
      rowKey={(row) => (isSet(row) ? row.key : row.name)}
      expansion={expansion}
    />
  );
  const resetting = scope.draft[MODEL_PATH]?.inherit === true;
  const target: Choosing | null =
    asking ??
    (resetting ? { path: MODEL_PATH, value: inForce, label: inForce, module: null } : null);
  const targetModule =
    target?.module == null ? undefined : modules.find((module) => module.id === target.module);
  // The model in use when the library does not list it (a name saved before, or a box that cannot be read).
  const unlisted =
    inForce !== '' && library !== null && !models.some((model) => model.name === inForce);
  // The model in use with nothing else known of it: its name, a note, In use; no details, no action.
  const aloneColumns = useMemo<TableColumn<{ name: string; note: string | null }>[]>(
    () => [
      {
        key: 'name',
        header: t('modelLibrary.columnModel'),
        render: (alone) => (
          <CellStack value={<span>{alone.name}</span>} detail={alone.note ?? undefined} whole />
        ),
      },
      {
        key: 'use',
        header: t('modelLibrary.columnUse'),
        width: USE_WIDTH,
        render: () => inUseBadge(t),
      },
    ],
    [t],
  );
  const inUseAlone = (note: string | null) => (
    <Table
      label={detectionName}
      columns={aloneColumns}
      rows={[{ name: inForce, note }]}
      rowKey={(alone) => alone.name}
    />
  );

  // Detection off and no module with models of its own: nothing to show.
  if (!detector && byModule.length === 0) return null;
  // A user who may not manage the box sees the model in use, read only, as before the library.
  if (failure === 'forbidden') {
    return (
      <SettingGroup title={t('modelLibrary.title')} variant="plain">
        <div className={styles.group}>
          <SettingSubheading path={MODEL_PATH}>{detectionName}</SettingSubheading>
          {inForce !== '' && inUseAlone(null)}
        </div>
      </SettingGroup>
    );
  }

  return (
    <SettingGroup
      title={t('modelLibrary.title')}
      info={t('modelLibrary.info')}
      variant="plain"
      action={
        detector && library !== null && library.customFamilies.length > 0 ? (
          <Button
            type="button"
            onClick={() => {
              setAdding('new');
            }}
          >
            {t('modelLibrary.add')}
          </Button>
        ) : undefined
      }
    >
      <RowActions value={rowActions}>
        <div ref={measureRoom} className={styles.lists}>
          {/* Grouped by what the models are for: Detection, then each module under its own name. */}
          {detector && (
            <div className={styles.group} data-model-families={familiesOf(detectors)}>
              {/* One title: the heading is `detection.model`'s, with its mark and reset (the list is its control). */}
              <SettingSubheading
                path={MODEL_PATH}
                marked={modelCaption.marked}
                reset={modelCaption.reset}
              >
                {detectionName}
              </SettingSubheading>
              {library === null && failure === 'failed' ? (
                <Callout tone="danger">
                  {t('modelLibrary.readFailed')}{' '}
                  <Button type="button" variant="link" onClick={refresh}>
                    {t('modelLibrary.tryAgain')}
                  </Button>
                </Callout>
              ) : library === null ? (
                // The first read: the rows' places, never a line of words (README rule 24).
                <div className={styles.skeleton} aria-hidden="true">
                  <Skeleton shape="block" height="var(--size-two-line-row)" />
                  <Skeleton shape="block" height="var(--size-two-line-row)" />
                  <Skeleton shape="block" height="var(--size-two-line-row)" />
                </div>
              ) : (
                <>
                  {unlisted && inUseAlone(t('modelLibrary.notInLibrary'))}
                  {list(detectionName, detectors)}
                </>
              )}
            </div>
          )}
          {byModule.map(({ module, models: listed }) => {
            const runs = activeReindex(reindex.runs, module.id);
            // Stale hours with no run for them, on a module whose set is chosen here: a reindex not started.
            const notStarted =
              runs.length === 0 &&
              listed.some((model) => model.set !== null) &&
              reindexes(module.id) &&
              staleHours(reindex.stale, module.id) > 0;
            return (
              <div
                key={module.id}
                className={styles.group}
                data-model-families={familiesOf(listed)}
              >
                <SettingSubheading>{module.name}</SettingSubheading>
                {runs.length > 0 && (
                  // Until its older footage is read again with the set in use: what is not found yet, and how far it has gone.
                  <Callout tone="info">
                    {t('modelLibrary.reindexing', {
                      words:
                        own(module.id, 'models.reindexing') ?? t('modelLibrary.reindexingWords'),
                      percent: reindexPercent(runs),
                    })}
                  </Callout>
                )}
                {notStarted && (
                  <Callout
                    tone="warning"
                    action={
                      <Button
                        type="button"
                        variant="link"
                        busy={retrying === module.id}
                        saveFailure={reindexFailures.of(module.id)}
                        onClick={() => {
                          retryReindex(module.id);
                        }}
                      >
                        {t('modelLibrary.retry')}
                      </Button>
                    }
                  >
                    {t('modelLibrary.reindexNotStarted', {
                      count: staleHours(reindex.stale, module.id),
                    })}
                  </Callout>
                )}
                {list(module.name, listed)}
              </div>
            );
          })}
          <span className="sr-only" role="status">
            {said}
          </span>
        </div>
      </RowActions>
      {actions.announcer}
      {target !== null && (
        <ConfirmDialog
          title={
            target.path === MODEL_PATH
              ? t('modelLibrary.switchTitle', { model: target.value })
              : // The set by its name as people read it, the module by its name; never an id.
                targetModule === undefined
                ? t('modelLibrary.chooseTitleAlone', { model: target.label })
                : t('modelLibrary.chooseTitle', { model: target.label, module: targetModule.name })
          }
          confirmLabel={
            target.path === MODEL_PATH
              ? t('modelLibrary.switchConfirm')
              : reindexes(target.module)
                ? t('modelLibrary.switchAndReindex')
                : t('modelLibrary.chooseConfirm')
          }
          busy={switching !== null || reindexing}
          saveFailure={switchFailures.of('switch')}
          onCancel={() => {
            // Always: a save or a reindex in flight still lands, and a reindex not started is offered again in its group.
            if (asking === null) scope.discard([MODEL_PATH]);
            setAsking(null);
            setReindexing(false);
          }}
          onConfirm={() => {
            // The choice saved already (its reindex was refused): the retry asks for the reindex alone.
            if (
              asking !== null &&
              asking.module !== null &&
              reindexes(asking.module) &&
              choiceText(scope.stored(asking.path)?.value ?? null) === asking.value
            ) {
              switchFailures.succeed('switch');
              setReindexing(true);
              reindexAfterSwitch(asking.module, t('modelLibrary.switchAndReindex'));
              return;
            }
            if (asking !== null) {
              scope.setDraft(asking.path, { wire: asking.value, complete: true });
            }
            setSwitching(target.path);
            saveModel.current = true;
          }}
        >
          {target.path === MODEL_PATH
            ? t('modelLibrary.switchBody')
            : // The module says what its stored data does at a switch in its own words; the core's otherwise.
              ((target.module === null ? null : own(target.module, 'models.chooseBody')) ??
              t('modelLibrary.chooseBody'))}
        </ConfirmDialog>
      )}
      {switchFailures.announcer}
      {reindexFailures.announcer}
      {adding !== null && library !== null && (
        <CustomModelDialog
          families={library.customFamilies}
          testing={adding === 'new' ? null : adding}
          onClose={() => {
            setAdding(null);
            refresh();
          }}
          onChanged={refresh}
        />
      )}
    </SettingGroup>
  );
}
