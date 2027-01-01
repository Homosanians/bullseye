import type { TFunction } from 'i18next';
import {
  AlertTriangle,
  Check,
  CircleAlert,
  Cpu,
  Gauge,
  Info,
  KeyRound,
  MemoryStick,
  RotateCcw,
  ShieldAlert,
} from 'lucide-react';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import {
  PROBLEM_MODULE_DATA_DEPENDENTS,
  type Device,
  type ModuleDataDependent,
  type ModuleInfo,
} from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { COMING_LATER } from '../../modules/comingLater';
import { Badge } from '../../components/Badge';
import { Callout } from '../../components/Callout';
import { CheckboxTree } from '../../components/CheckboxTree';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { FactList, FactRow, type FactTone } from '../../components/FactRow';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { Status } from '../../components/Status';
import { Switch } from '../../components/Switch';
import { keyframeHintOf } from '../../modules/cameraHints';
import { contributionsAt, drawnRows } from '../../modules/contributions';
import { ModuleSettings } from '../../modules/ModuleSettings';
import { moduleMissingKey } from '../../modules/modelTasks';
import { ModulePanelSlot } from '../../modules/modulePanels';
import { useModuleWords } from '../../modules/moduleWords';
import { isModuleOn, MODULES_CHANGED, useModules } from '../../modules/useModules';
import { formatBytes } from '../dashboardFacts';
import { describeError } from '../errors';
import { ownAtCamera, useCameraScopes } from './cameraScopes';
import { CamerasThatDiffer } from './CamerasThatDiffer';
import { current } from './fields';
import { intelligenceTabHref, modelLibraryHref } from './intelligenceHrefs';
import {
  downloadFailureWords,
  ModuleDownloadActions,
  downloadsWith,
  useDownloadProgress,
} from './ModuleModels';
import { SectionForm } from './SectionForm';
import styles from './settings.module.css';
import { spanWords } from './spanWords';
import type { SettingsScope } from './useSettingsScope';

/*
 * A module's tab on Settings › Intelligence: its one home. Its switch
 * and the cameras it runs on, its own settings, what it shares with other modules (links to the core
 * tabs, never a copy of their settings), what it is, what it may touch, and the deletion of its
 * data. While it is off its settings and what it shares are not drawn and their
 * values are kept; the switch, the cameras and what it is stay. Nothing here names a module: all of
 * it is read from `GET modules`.
 */

export const LICENCE_WORDS: Readonly<Record<ModuleInfo['licenceKind'], string>> = {
  free: 'Free',
  paid: 'Paid',
  trial: 'Trial',
};

/**
 * A state other than on or off, as a status badge in its tone: where the module's reach would be,
 * and beside its switch. Not available yet is neutral: nothing is wrong, and nothing is to be done.
 */
const stateWords = (
  t: TFunction,
): Partial<
  Record<ModuleInfo['state'], { text: string; tone: 'warning' | 'danger' | 'neutral' }>
> => ({
  failed: { text: 'Failed', tone: 'danger' },
  needs_models: { text: 'Needs models', tone: 'warning' },
  no_worker: { text: t('modulePlacement.noWorker'), tone: 'warning' },
  unavailable: { text: t('moduleAvailability.comingLater'), tone: 'neutral' },
});

/** The badge of a module's state; while the models it needs come, that, as nothing is left to do. */
export const stateBadge = (t: TFunction, module: ModuleInfo) =>
  module.state === 'needs_models' && module.modelDownload?.running === true
    ? ({ text: t('tier2.modules.downloading'), tone: 'neutral' } as const)
    : stateWords(t)[module.state];

/**
 * What a module that needs models lacks, in one sentence: one task missing in the module's own
 * words (its `MISSING_TASK_KEYS`, "Smart search needs its text model."), else the core's count. A
 * box that names none (an older one, or two half sets) is said as one model.
 */
export function missingWords(
  t: TFunction,
  own: (module: string, key: string) => string | null,
  module: ModuleInfo,
): string {
  const missing = module.missingModels ?? [];
  const one = missing.length === 1 ? missing[0] : undefined;
  const key = one === undefined ? null : moduleMissingKey(module.id, one.task);
  return (
    (key === null ? null : own(key.module, key.key)) ??
    t('tier2.modules.missingModels', { count: Math.max(missing.length, 1) })
  );
}

/** A permission's words, by its name; a name this app does not know reads as it is. */
const PERMISSION_WORDS: Readonly<Record<string, string>> = {
  'footage.read': 'Read recorded footage',
  'notifications.delivery': 'Decide how notices are delivered',
};

const LEVEL_LOOK: Readonly<
  Record<ModuleInfo['permissions'][number]['level'], { word: string; tone: FactTone }>
> = {
  normal: { word: 'Normal', tone: 'neutral' },
  sensitive: { word: 'Sensitive', tone: 'warning' },
  privileged: { word: 'Privileged', tone: 'danger' },
};

const HARDWARE_WORDS: Readonly<Record<string, string>> = {
  cpu: 'CPU',
  intel_gpu: 'Intel GPU',
  nvidia: 'NVIDIA GPU',
};

const SIGNING_WORDS: Readonly<Record<string, string>> = {
  bullseye: 'Bullseye',
  partner: 'Verified partner',
  community: 'Community',
  unsigned: 'Unsigned',
};

/**
 * The modules whose manifest declares tier-2 work: they share the analysis budget. Read from the
 * manifests the app ships with until the settings schema is in `GET modules`; a module
 * without a copy here is not said to share it.
 */
const TIER2_MODULES: ReadonlySet<string> = new Set(
  Object.values(
    import.meta.glob<{ id: string; tier2?: unknown }>('../../modules/*/manifest.json', {
      eager: true,
      import: 'default',
    }),
  )
    .filter((manifest) => manifest.tier2 !== undefined)
    .map((manifest) => manifest.id),
);

const ALL_CAMERAS = 'modules:all-cameras';

/** Whether a module's switch is on for a camera, with the unsaved edits of both layers. */
function onForCamera(camera: SettingsScope | undefined, global: SettingsScope, path: string) {
  const edit = camera?.draft[path];
  if (edit && !edit.inherit) return edit.wire === true;
  if (!edit && camera?.stored(path)?.source === 'camera')
    return camera.stored(path)?.value === true;
  return current(global, path) === true;
}

/** Where it runs: the worker it is placed on, this server (a null worker), or no worker. */
export const runsOn = (t: TFunction, module: ModuleInfo) =>
  module.state === 'no_worker'
    ? t('modulePlacement.noWorker')
    : (module.worker ?? t('modulePlacement.thisBox'));

/**
 * Whether its switch is disabled: not licensed, failed, or, while it is off, no worker can run it
 * or it is not available yet. A module that is on can always be switched off.
 */
export const switchBlocked = (module: ModuleInfo) =>
  !module.licensed ||
  module.state === 'failed' ||
  ((module.state === 'no_worker' || module.state === 'unavailable') && !module.on);

/**
 * The note under its switch: why it cannot run, or null. A module coming later (its manifest's
 * `comingLater`) has none: its "Coming later" badge says it all, and no model is missing.
 */
export const switchWhy = (t: TFunction, language: string, module: ModuleInfo): string | null =>
  !module.licensed
    ? 'Not licensed'
    : module.state === 'failed'
      ? 'Its manifest did not pass'
      : module.state === 'no_worker'
        ? noWorkerWhy(t, language, module)
        : module.state === 'unavailable' && !COMING_LATER.has(module.id)
          ? t('moduleAvailability.noModels')
          : null;

/** Why no worker can run it: the hardware its manifest requires that no worker has. */
function noWorkerWhy(t: TFunction, language: string, module: ModuleInfo): string {
  const words: Readonly<Record<string, string>> = {
    cpu: t('modulePlacement.hardware.cpu'),
    intel_gpu: t('modulePlacement.hardware.intel_gpu'),
    nvidia: t('modulePlacement.hardware.nvidia'),
  };
  if (module.unmet.length === 0) return t('modulePlacement.noWorker');
  const hardware = new Intl.ListFormat(language, { type: 'conjunction' }).format(
    module.unmet.map((name) => words[name] ?? name),
  );
  return t('modulePlacement.needs', { hardware });
}

/** The cameras a module runs on, with the page's unsaved edits; null until every camera's layer is read. */
function useReach(
  module: ModuleInfo,
  global: SettingsScope,
  devices: readonly Device[],
): Device[] | null {
  const cameras = useCameraScopes();
  if (devices.some((device) => !cameras.get(device.id)?.settings)) return null;
  return devices.filter((device) => onForCamera(cameras.get(device.id), global, module.switch));
}

/**
 * The Cameras list of a module's tab: "All cameras" over every camera, editing the switch's camera
 * layer. Every camera ticked stores the switch on globally with no camera exceptions; some ticked
 * store it off globally and on for each ticked camera. Saved with the page's Save bar.
 */
function CamerasList({
  module,
  global,
  devices,
}: {
  module: ModuleInfo;
  global: SettingsScope;
  devices: readonly Device[];
}) {
  const { t } = useTranslation('core');
  const cameras = useCameraScopes();
  const reach = useReach(module, global, devices);
  const path = module.switch;
  const ids = devices.map((device) => device.id);
  // A module read a keyframe gap late says so of the ticked cameras whose gap is long.
  const hint = keyframeHintOf(module.id);
  if (reach === null) return null;
  const ticked = reach.map((device) => device.id);
  const checked = new Set([...ticked, ...(ticked.length > 0 ? [ALL_CAMERAS] : [])]);
  const late = reach.flatMap((device) => {
    const gop = device.streams.find((stream) => stream.role === 'main')?.gopSeconds ?? null;
    return hint !== null && gop !== null && gop > hint.ceilingSeconds
      ? [t('tier2.modules.keyframeGap', { camera: device.name, seconds: gop })]
      : [];
  });

  function choose(next: Set<string>) {
    const picked = !next.has(ALL_CAMERAS)
      ? []
      : ids.some((id) => next.has(id))
        ? ids.filter((id) => next.has(id))
        : ids;
    const all = picked.length === ids.length;
    global.setDraft(path, { wire: all, complete: true, ...downloadsWith(module, all) });
    for (const id of ids) {
      const camera = cameras.get(id);
      if (!camera) continue;
      if (!all && picked.includes(id)) {
        camera.setDraft(path, { wire: true, complete: true, ...downloadsWith(module, true) });
      } else if (ownAtCamera(camera, path)) camera.reset(path);
    }
  }

  return (
    <>
      <CheckboxTree
        label={`Cameras ${module.name} runs on`}
        tickParents
        mixedTicksAll
        items={[
          {
            id: ALL_CAMERAS,
            label: 'All cameras',
            data: { 'setting-path': path },
            // Cameras that differ focuses a camera's box here (`data-camera`).
            children: devices.map((device) => ({
              id: device.id,
              label: device.name,
              data: { camera: device.id },
            })),
          },
        ]}
        checked={checked}
        onChange={choose}
      />
      {hint !== null && late.length > 0 && <SettingNote>{hint.words(t, late)}</SettingNote>}
    </>
  );
}

/**
 * A module's switch, the first card of its tab. It reads On while the module
 * runs on any camera, and names the cameras when that is some but not all; Off turns it off on
 * every camera (the global value off, each camera's own value back to it), and On, with no camera
 * picked, on for all. The Cameras card is where the cameras are picked. Its state other than on or
 * off is a badge beside it, why it cannot run its note, and while it needs models the way to
 * them under it at the card's width: Download with its size, then its progress. An unsaved On of a
 * module without its models says what saving downloads. Nothing while the module has no switch the settings list.
 *
 * `devices`: the cameras whose layers the page holds (`CameraScopesProvider`). Without them (a
 * settings search's card, or the cameras not read yet or not readable) a per-camera switch reads
 * the saved reach and cannot be changed: Off could not reach every camera. `linkToTab` then says
 * where it is changed (not on the tab itself).
 */
export function ModuleSwitch({
  module,
  global,
  devices,
  linkToTab = true,
}: {
  module: ModuleInfo;
  global: SettingsScope;
  devices?: readonly Device[];
  linkToTab?: boolean;
}) {
  const { t, i18n } = useTranslation('core');
  const cameras = useCameraScopes();
  // What it lacks, in its own words where it has them ("Smart search needs its text model.").
  const own = useModuleWords([module.id]);
  useDownloadProgress([module]);
  const path = module.switch;
  const perCamera = module.switchScopes.includes('camera');
  const shown = perCamera ? (devices ?? []) : [];
  const ready = shown.every((device) => cameras.get(device.id)?.settings);
  const stored = path === '' ? undefined : global.stored(path);
  if (stored === undefined) return null;
  const globalOn = current(global, path) === true;
  const reach = ready
    ? shown.filter((device) => onForCamera(cameras.get(device.id), global, path))
    : [];
  // No camera layers here: the saved reach, and no change it could not make whole.
  const savedOnly = perCamera && devices === undefined;
  const savedOn = savedOnly && global.draft[path] === undefined && module.on;
  const on = globalOn || reach.length > 0 || savedOn;
  const why = switchWhy(t, i18n.language, module);
  const some = reach.length > 0 && reach.length < shown.length;
  const note =
    why ??
    (some
      ? t('tier2.modules.onFor', {
          cameras: new Intl.ListFormat(i18n.language, { type: 'unit', style: 'short' }).format(
            reach.map((device) => device.name),
          ),
        })
      : null);
  const state = stateBadge(t, module);
  const missing = module.missingModels ?? [];
  const download = module.modelDownload ?? null;
  const size = formatBytes(download?.size ?? 0);
  const running = download?.running === true;
  // Said before the save that starts it: the models can be close to a gigabyte.
  const saving =
    global.draft[path]?.downloads ??
    shown
      .map((device) => cameras.get(device.id)?.draft[path]?.downloads)
      .find((bytes) => bytes !== undefined);
  const saveDownloads =
    why === null && !module.on && !running && download !== null && saving !== undefined
      ? t('tier2.modules.saveDownloads', { count: download.models, size: formatBytes(saving) })
      : null;
  const coming = !running
    ? null
    : module.on
      ? t('tier2.modules.downloadingModels', { count: download.models, size })
      : t('tier2.modules.downloadingOff', { count: download.models, size });
  const needs = why === null && module.state === 'needs_models' && !running;
  const failed =
    needs && download?.failed != null
      ? `${t('tier2.modules.downloadFailed')} ${downloadFailureWords(t, download.failed)}`
      : null;

  function set(next: boolean) {
    global.setDraft(path, { wire: next, complete: true, ...downloadsWith(module, next) });
    for (const device of shown) {
      const camera = cameras.get(device.id);
      if (camera && ownAtCamera(camera, path)) camera.reset(path);
    }
  }

  return (
    <SettingGroup
      footer={
        download !== null && (running || needs) ? (
          <ModuleDownloadActions module={module} download={download} size={size} />
        ) : undefined
      }
    >
      <SettingRow
        label={module.name}
        labelFor="group"
        info={stored.description}
        badge={state ? <Badge tone={state.tone}>{state.text}</Badge> : undefined}
        path={path}
        error={global.errors[path]}
        note={note}
        marked={false}
      >
        {(ids) => (
          <Switch
            label={module.name}
            hideLabel
            checked={on}
            disabled={switchBlocked(module) || !ready || savedOnly}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={set}
          />
        )}
      </SettingRow>
      {savedOnly && linkToTab && (
        <SettingNote>
          <a href={intelligenceTabHref(module.id)} className={styles.link}>
            {t('tier2.modules.chooseCameras')}
          </a>
        </SettingNote>
      )}
      {/* Read out as it changes: the size before the save, the start, a failure. Never the percent. */}
      <Status className="sr-only">{saveDownloads ?? coming ?? failed}</Status>
      {/* At the card's width: the switch's column is too narrow for a sentence. */}
      {saveDownloads !== null && <SettingNote>{saveDownloads}</SettingNote>}
      {coming !== null && <SettingNote>{coming}</SettingNote>}
      {needs && (
        <SettingNote>
          {missingWords(t, own, module)} {failed !== null && `${failed} `}
          <a href={modelLibraryHref(missing[0]?.family)} className={styles.link}>
            {download === null
              ? t('tier2.modules.installModels', { count: Math.max(missing.length, 1) })
              : t('tier2.modules.seeModels', { count: Math.max(missing.length, 1) })}
          </a>
        </SettingNote>
      )}
    </SettingGroup>
  );
}

/**
 * What a module costs: the memory, CPU and accelerator time its manifest declares,
 * marked estimated until they were measured on a server, and its restarts. A figure that
 * is not declared, or that the system does not report, says so.
 */
export function ModuleResources({ module }: { module: ModuleInfo }) {
  const { t } = useTranslation('core');
  const declared = (value: number, words: string) =>
    value <= 0
      ? t('tier2.modules.notDeclared')
      : module.measured
        ? words
        : t('tier2.modules.estimate', { value: words });
  const { memoryMiB, cpuShare, gpuSecondsPerHour } = module.budget;
  const title = t('tier2.modules.resources');
  return (
    <SettingGroup title={title} info={t('tier2.modules.figuresInfo')}>
      <FactList label={title}>
        <FactRow
          icon={MemoryStick}
          tone="neutral"
          mark={t('tier2.modules.memory')}
          label={t('tier2.modules.memory')}
          value={declared(memoryMiB, t('tier2.modules.mib', { count: memoryMiB }))}
        />
        <FactRow
          icon={Cpu}
          tone="neutral"
          mark={t('tier2.modules.cpu')}
          label={t('tier2.modules.cpu')}
          value={declared(
            cpuShare,
            t('tier2.modules.cpuShare', { share: Math.round(cpuShare * 100) }),
          )}
        />
        <FactRow
          icon={Gauge}
          tone="neutral"
          mark={t('tier2.modules.gpu')}
          label={t('tier2.modules.gpu')}
          value={declared(
            gpuSecondsPerHour,
            t('tier2.modules.perHour', { span: spanWords(t, gpuSecondsPerHour) }),
          )}
        />
        <FactRow
          icon={RotateCcw}
          tone="neutral"
          mark={t('tier2.modules.restarts')}
          label={t('tier2.modules.restarts')}
          value={t('tier2.modules.notReported')}
        />
      </FactList>
    </SettingGroup>
  );
}

/** The other modules' rows that go with a module's data, read while it is off; reread after a delete. */
function useDataDependents(module: ModuleInfo): {
  list: readonly ModuleDataDependent[];
  reload: () => void;
} {
  const api = useApi();
  const [list, setList] = useState<readonly ModuleDataDependent[]>([]);
  const [round, setRound] = useState(0);
  const asks = module.tables.length > 0 && !module.on;
  useEffect(() => {
    if (!asks) return;
    let current = true;
    api.getModuleData(module.id).then(
      (data) => {
        if (current) setList(data.dependents);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, module.id, asks, round]);
  return {
    list: asks ? list : [],
    reload: () => {
      setRound((was) => was + 1);
    },
  };
}

/** One line of the confirmation: what of another module goes with the data, by what it is. */
function dependentWords(t: TFunction, one: ModuleDataDependent): string {
  const values = { count: one.count, module: one.moduleName };
  if (one.what === 'enrichments') return t('moduleData.alsoResults', values);
  if (one.what === 'tier2_jobs') return t('moduleData.alsoJobs', values);
  if (one.what === 'embeddings') return t('moduleData.alsoVectors', values);
  return t('moduleData.alsoRows', values);
}

/** Whether a module that is on draws rows on its own tab: its Settings card is drawn only then. */
function useHasOwnRows(module: ModuleInfo, global: SettingsScope): boolean {
  const modules = useModules();
  return contributionsAt(modules, 'module').some(
    (entry) =>
      entry.module.id === module.id &&
      drawnRows(module.id, entry.contribution).some((path) => global.stored(path) !== undefined),
  );
}

/**
 * What the module uses that other modules share, each a sentence and a link to the core tab that
 * holds it (core pages only link): the analysis budget, for a module with tier-2
 * work, naming the other such modules that are on; its models, for a module that names any.
 */
function SharedCard({ module }: { module: ModuleInfo }) {
  const { t, i18n } = useTranslation('core');
  const modules = useModules();
  const budget = TIER2_MODULES.has(module.id);
  const models = module.models.length > 0;
  if (!budget && !models) return null;
  const others = modules
    .filter(
      (other) =>
        other.id !== module.id && TIER2_MODULES.has(other.id) && isModuleOn(modules, other.id),
    )
    .map((other) => other.name);
  const sharedWith = new Intl.ListFormat(i18n.language, { type: 'conjunction' }).format(others);
  return (
    <SettingGroup title={t('tier2.modules.shared')}>
      {budget && (
        <>
          <SettingNote>
            {others.length > 0
              ? t('tier2.modules.budgetShared', { modules: sharedWith })
              : t('tier2.modules.budgetAlone')}
          </SettingNote>
          <ActionLinks label={t('tier2.modules.budgetLinks', { module: module.name })}>
            <a href={intelligenceTabHref('budget')} className={styles.link}>
              {t('tier2.modules.budgetLink')}
            </a>
          </ActionLinks>
        </>
      )}
      {models && (
        <>
          <SettingNote>{t('tier2.modules.modelsOn')}</SettingNote>
          <ActionLinks label={t('tier2.modules.modelsLinks', { module: module.name })}>
            <a href={intelligenceTabHref('models')} className={styles.link}>
              {t('tier2.modules.modelsLink')}
            </a>
          </ActionLinks>
        </>
      )}
    </SettingGroup>
  );
}

/**
 * A module's switch and its own settings, as a settings search shows its card
 * (`module:<id>`): the switch as its tab draws it, and what it contributes to its tab.
 */
export function ModuleSwitchesCard({
  scope,
  module: id,
}: {
  scope: SettingsScope;
  module: string;
}) {
  const modules = useModules();
  const module = modules.find((one) => one.id === id);
  if (!module || module.switch === '' || !scope.stored(module.switch)) return null;
  return (
    <>
      <ModuleSwitch module={module} global={scope} />
      <ModuleSettings target="module" module={id} scope={scope} />
    </>
  );
}

/**
 * A module's tab: its switch and cameras, its own settings, what it shares, what it is, what it may
 * touch, and the deletion of its data. The page's one `CameraScopesProvider` and Save bar are drawn
 * around it (`IntelligenceSection`).
 */
export function ModuleTab({
  module,
  global,
  devices,
  devicesFailure = null,
}: {
  module: ModuleInfo;
  global: SettingsScope;
  /** The cameras; undefined while they are read or when they cannot be: the saved reach is shown. */
  devices: readonly Device[] | undefined;
  /** Why the cameras cannot be read, said where the Cameras list would be. */
  devicesFailure?: string | null;
}) {
  const api = useApi();
  const { t } = useTranslation('core');
  const modules = useModules();
  // By module: the tab stays drawn from one module to the next, and an answer may come after the change.
  const [deleteFailures, setDeleteFailures] = useState<Readonly<Record<string, string | null>>>({});
  const deleteFailure = deleteFailures[module.id] ?? null;
  const setDeleteFailure = (words: string | null) => {
    setDeleteFailures((was) => ({ ...was, [module.id]: words }));
  };
  // What other modules lose with this one's data, said in the confirmation before anything goes.
  const dependents = useDataDependents(module);
  const blocked = switchBlocked(module);
  const perCamera =
    module.switchScopes.includes('camera') && (devices === undefined || devices.length > 0);
  // An off module's settings are not drawn, and their values are kept.
  const on = isModuleOn(modules, module.id);
  const ownRows = useHasOwnRows(module, global);
  // The cameras listed by name: a camera only the AI host reports, or one deleted, has no row.
  const names = new Map((devices ?? []).map((device) => [device.id, device.name]));

  async function deleteData() {
    setDeleteFailure(null);
    try {
      await api.deleteModuleData(
        module.id,
        dependents.list.reduce((sum, one) => sum + one.count, 0),
      );
      window.dispatchEvent(new Event(MODULES_CHANGED));
      dependents.reload();
    } catch (error) {
      // The count changed since it was said: say the new one, and nothing went.
      if (error instanceof ApiError && error.problem.type === PROBLEM_MODULE_DATA_DEPENDENTS) {
        dependents.reload();
      }
      setDeleteFailure(describeError(error).title);
    }
  }

  return (
    <div className={styles.stack}>
      {module.problems.length > 0 && (
        <FactList label="Why it failed">
          {module.problems.map((problem) => (
            <FactRow
              key={problem}
              icon={CircleAlert}
              tone="danger"
              mark="Problem"
              label={problem}
              value=""
            />
          ))}
        </FactList>
      )}
      <SectionForm scope={global} name={module.name}>
        <ModuleSwitch module={module} global={global} devices={devices} linkToTab={false} />
        {/* While the cameras are read there is no list yet; when they cannot be, it says why. */}
        {perCamera && !blocked && (devices !== undefined || devicesFailure !== null) && (
          <SettingGroup title="Cameras">
            {devices === undefined ? (
              <Callout tone="danger">
                {t('tier2.modules.camerasUnread', { reason: devicesFailure ?? '' })}
              </Callout>
            ) : (
              <CamerasList module={module} global={global} devices={devices} />
            )}
          </SettingGroup>
        )}
        {on && ownRows && (
          <SettingGroup title={t('tier2.modules.settings')}>
            <ModuleSettings target="module" module={module.id} scope={global} />
          </SettingGroup>
        )}
      </SectionForm>
      {/* What the module adds of its own after its settings (its folder's modulePanel.tsx). */}
      {on && <ModulePanelSlot module={module} />}
      {on && <CamerasThatDiffer module={module} names={names} />}
      {on && <SharedCard module={module} />}
      <SettingGroup title="About">
        <FactList label="About">
          <FactRow
            icon={KeyRound}
            tone={module.licensed ? 'neutral' : 'warning'}
            mark="Licence"
            label="Licence"
            value={module.licensed ? LICENCE_WORDS[module.licenceKind] : 'Not licensed'}
          />
          <FactRow
            icon={Cpu}
            tone="neutral"
            mark="Runs on"
            label="Runs on"
            value={runsOn(t, module)}
          />
          {module.prefers.length > 0 && (
            <FactRow
              icon={Cpu}
              tone="neutral"
              mark="Faster on"
              label="Faster on"
              value={module.prefers.map((name) => HARDWARE_WORDS[name] ?? name).join(' or ')}
            />
          )}
          <FactRow
            icon={Info}
            tone="neutral"
            mark="Version"
            label="Version"
            value={module.version}
          />
          {module.models.length > 0 && (
            <FactRow
              icon={Info}
              tone="neutral"
              mark="Models"
              label="Models"
              value={module.models.join(', ')}
            />
          )}
          <FactRow
            icon={module.signing === 'unsigned' ? AlertTriangle : Check}
            tone={module.signing === 'unsigned' ? 'warning' : 'neutral'}
            mark="Signed by"
            label="Signed by"
            value={SIGNING_WORDS[module.signing] ?? module.signing}
          />
        </FactList>
      </SettingGroup>
      <ModuleResources module={module} />
      {module.permissions.length > 0 && (
        <SettingGroup title="Permissions">
          <FactList label="Permissions">
            {module.permissions.map((permission) => (
              <FactRow
                key={permission.name}
                icon={permission.level === 'normal' ? Check : ShieldAlert}
                tone={LEVEL_LOOK[permission.level].tone}
                mark={LEVEL_LOOK[permission.level].word}
                label={PERMISSION_WORDS[permission.name] ?? permission.name}
                value={LEVEL_LOOK[permission.level].word}
              />
            ))}
          </FactList>
        </SettingGroup>
      )}
      {module.tables.length > 0 && (
        <SettingGroup title="Data">
          <ConfirmAction
            key={module.id}
            label="Delete this module's data"
            destructive
            disabled={module.on}
            confirmLabel="Delete"
            onConfirm={deleteData}
          >
            <p>{t('moduleData.deletes', { module: module.name })}</p>
            {dependents.list.map((one) => (
              <p key={`${one.module}-${one.what}`}>{dependentWords(t, one)}</p>
            ))}
          </ConfirmAction>
          {module.on && <SettingNote>Switch it off on every camera first.</SettingNote>}
          {deleteFailure !== null && <Callout tone="danger">{deleteFailure}</Callout>}
        </SettingGroup>
      )}
    </div>
  );
}
