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
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import {
  PROBLEM_MODULE_DATA_DEPENDENTS,
  type Device,
  type ModelLibrary,
  type ModuleDataDependent,
  type ModuleInfo,
  type ModuleStateName,
} from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { Callout } from '../../components/Callout';
import { CheckboxTree } from '../../components/CheckboxTree';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { FactList, FactRow, type FactTone } from '../../components/FactRow';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import { SidePanel } from '../../components/SidePanel';
import { Table, type TableColumn } from '../../components/Table';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { ModuleSettings, moduleHref } from '../../modules/ModuleSettings';
import { useModules, MODULES_CHANGED } from '../../modules/useModules';
import { targetOf } from '../../modules/targets';
import { navigate } from '../../navigation';
import { areaHref } from '../areas';
import { describeError } from '../errors';
import { CameraScopesProvider, LayersSaveBar, useCameraScopes } from './cameraScopes';
import { current, OnOffSetting } from './fields';
import { keyframeHintOf } from '../../modules/cameraHints';
import { useModelLibrary } from './ModelLibrary';
import { spanWords } from './spanWords';
import { SectionForm } from './SectionForm';
import { moduleSwitches, sectionPaths, settingPlaces } from './sectionPaths';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/*
 * Settings › Modules: the platform's one home for its modules, as
 * the Cameras page is for cameras. A table of the modules the box has; a row opens the module's
 * panel: its switch and the cameras it runs on (the same setting a camera's panel shows), its
 * machinery contributed to its panel, links to its settings elsewhere, what it is, what it may
 * touch, and the deletion of its data. Nothing here names a module: all of it is read from
 * `GET modules`.
 */

const LICENCE_WORDS: Readonly<Record<ModuleInfo['licenceKind'], string>> = {
  free: 'Free',
  paid: 'Paid',
  trial: 'Trial',
};

/** A state other than on or off, as a status badge in its tone: where the module's reach would be, and beside its switch. */
export const stateWords = (
  t: TFunction,
): Partial<Record<ModuleInfo['state'], { text: string; tone: 'warning' | 'danger' }>> => ({
  failed: { text: 'Failed', tone: 'danger' },
  needs_models: { text: 'Needs models', tone: 'warning' },
  no_worker: { text: t('modulePlacement.noWorker'), tone: 'warning' },
});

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

const ALL_CAMERAS = 'modules:all-cameras';

/** Whether a module's switch is on for a camera, with the unsaved edits of both layers. */
function onForCamera(camera: SettingsScope | undefined, global: SettingsScope, path: string) {
  const edit = camera?.draft[path];
  if (edit && !edit.inherit) return edit.wire === true;
  if (!edit && camera?.stored(path)?.source === 'camera')
    return camera.stored(path)?.value === true;
  return current(global, path) === true;
}

const ownAtCamera = (camera: SettingsScope, path: string) => {
  const edit = camera.draft[path];
  return edit ? !edit.inherit : camera.stored(path)?.source === 'camera';
};

/** The cameras a module's switch is on for, with the page's unsaved edits. */
function useReach(module: ModuleInfo, global: SettingsScope, cameraIds: readonly string[]) {
  const cameras = useCameraScopes();
  return cameraIds.filter((id) => onForCamera(cameras.get(id), global, module.switch));
}

/** "All", "All but 1", "2 cameras", "Off"; a failed or unlicensed module is off whatever it says. */
function reachText(
  module: ModuleInfo,
  global: SettingsScope,
  on: readonly string[],
  total: number,
) {
  if (!module.licensed || module.switch === '') return 'Off';
  if (!module.switchScopes.includes('camera') || total === 0) {
    return current(global, module.switch) === true ? 'All' : 'Off';
  }
  if (on.length === total) return 'All';
  if (on.length === 0) return 'Off';
  if (current(global, module.switch) === true) return `All but ${String(total - on.length)}`;
  return `${String(on.length)} ${on.length === 1 ? 'camera' : 'cameras'}`;
}

/**
 * Whether a module still lacks a model it needs (1f Q7): a task its manifest lists that no model
 * of the library has present and verified (installed, or built in). A download running or a model
 * not yet confirmed does not count. Null while the library is not read.
 */
export function needsModels(module: ModuleInfo, library: ModelLibrary | null): boolean | null {
  if (module.models.length === 0) return false;
  if (library === null) return null;
  return module.models.some(
    (task) =>
      !library.models.some(
        (model) =>
          model.task === task && (model.state === 'installed' || model.state === 'built_in'),
      ),
  );
}

/**
 * The state a module shows: the box's, or "Needs models" while a model it needs is not in the
 * library yet (1f Q7; the box does not report that state, the web reads it from the library).
 */
export function shownState(module: ModuleInfo, library: ModelLibrary | null): ModuleStateName {
  return (module.state === 'on' || module.state === 'off') && needsModels(module, library) === true
    ? 'needs_models'
    : module.state;
}

function CamerasCell({
  module,
  global,
  cameraIds,
  library,
}: {
  module: ModuleInfo;
  global: SettingsScope;
  cameraIds: readonly string[];
  library: ModelLibrary | null;
}) {
  const on = useReach(module, global, cameraIds);
  const { t } = useTranslation('core');
  const state = stateWords(t)[shownState(module, library)];
  if (state) return <Badge tone={state.tone}>{state.text}</Badge>;
  return <>{reachText(module, global, on, cameraIds.length)}</>;
}

/** Where it runs: the worker it is placed on, this box (a null worker), or no worker (1f D17). */
export const runsOn = (t: TFunction, module: ModuleInfo) =>
  module.state === 'no_worker'
    ? t('modulePlacement.noWorker')
    : (module.worker ?? t('modulePlacement.thisBox'));

/**
 * Whether its switch is disabled: not licensed, failed, or no worker can run it while it is off. A
 * module that is on can always be switched off.
 */
const switchBlocked = (module: ModuleInfo) =>
  !module.licensed || module.state === 'failed' || (module.state === 'no_worker' && !module.on);

/** The note under its switch: why it cannot run, or null. */
const switchWhy = (t: TFunction, language: string, module: ModuleInfo): string | null =>
  !module.licensed
    ? 'Not licensed'
    : module.state === 'failed'
      ? 'Its manifest did not pass'
      : module.state === 'no_worker'
        ? noWorkerWhy(t, language, module)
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

/**
 * The Cameras list of a module's panel: "All cameras" over every camera, editing the switch's
 * camera layer. Every camera ticked stores the switch on globally with no camera exceptions; some
 * ticked store it off globally and on for each ticked camera. Saved with the page's Save bar.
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
  const path = module.switch;
  const ids = devices.map((device) => device.id);
  const ticked = ids.filter((id) => onForCamera(cameras.get(id), global, path));
  const checked = new Set([...ticked, ...(ticked.length > 0 ? [ALL_CAMERAS] : [])]);
  // A module read a keyframe gap late says so of the ticked cameras whose gap is long (1f Task 1).
  const hint = keyframeHintOf(module.id);
  const late = devices.flatMap((device) => {
    const gop = device.streams.find((stream) => stream.role === 'main')?.gopSeconds ?? null;
    return hint !== null && ticked.includes(device.id) && gop !== null && gop > hint.ceilingSeconds
      ? [t('tier2.modules.keyframeGap', { camera: device.name, seconds: gop })]
      : [];
  });
  if (cameras.size < ids.length || ids.some((id) => !cameras.get(id)?.settings)) {
    return null;
  }

  function choose(next: Set<string>) {
    const picked = !next.has(ALL_CAMERAS)
      ? []
      : ids.some((id) => next.has(id))
        ? ids.filter((id) => next.has(id))
        : ids;
    const all = picked.length === ids.length;
    global.setDraft(path, { wire: all, complete: true });
    for (const id of ids) {
      const camera = cameras.get(id);
      if (!camera) continue;
      if (!all && picked.includes(id)) camera.setDraft(path, { wire: true, complete: true });
      else if (ownAtCamera(camera, path)) camera.reset(path);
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
            children: devices.map((device) => ({ id: device.id, label: device.name })),
          },
        ]}
        checked={checked}
        onChange={choose}
      />
      {hint !== null && late.length > 0 && <SettingNote>{hint.words(t, late)}</SettingNote>}
    </>
  );
}

/** A module's panel: its switch and cameras, its own settings, where the rest are, what it is. */
function ModulePanel({
  module,
  global,
  devices,
  modal,
  footer,
  onClose,
  library,
}: {
  module: ModuleInfo;
  global: SettingsScope;
  devices: readonly Device[];
  modal: boolean;
  /** The Save bar, when the panel is over the page (a phone). */
  footer?: ReactNode;
  onClose: () => void;
  /** The model library, for "Needs models" (1f Q7); null while not read. */
  library: ModelLibrary | null;
}) {
  const api = useApi();
  const { t, i18n } = useTranslation('core');
  const [deleteFailure, setDeleteFailure] = useState<string | null>(null);
  const [deleting, setDeleting] = useState(false);
  // What other modules lose with this one's data, said in the confirmation before anything goes.
  const dependents = useDataDependents(module);
  const blocked = switchBlocked(module);
  const why = switchWhy(t, i18n.language, module);
  const elsewhere = module.contributes.settings
    .map((contribution) => ({ contribution, target: targetOf(contribution.target) }))
    .filter((entry) => entry.target !== undefined && entry.target.kind !== 'modules');
  const perCamera = module.switchScopes.includes('camera') && devices.length > 0;
  const shown = shownState(module, library);
  const state = stateWords(t)[shown];
  // Needs models (1f Q7): its models are in the library on Intelligence while it is on.
  const download =
    shown !== 'needs_models' ? null : module.on ? (
      <a href={`${areaHref('settings')}/intelligence`} className={styles.link}>
        {t('tier2.modules.downloadModels')}
      </a>
    ) : (
      t('tier2.modules.downloadWhenOn')
    );

  async function deleteData() {
    setDeleting(true);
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
    } finally {
      setDeleting(false);
    }
  }

  return (
    <SidePanel
      title={module.name}
      mode={modal ? 'modal' : 'docked'}
      onClose={onClose}
      footer={footer}
      scope={modal ? 'global' : undefined}
    >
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
        <SectionForm scope={global} name={module.name} savesWithBar>
          <div className={styles.panelForm}>
            {module.switch !== '' && global.stored(module.switch) && (
              <SettingGroup>
                <OnOffSetting
                  scope={global}
                  layer="global"
                  path={module.switch}
                  label={module.name}
                  badge={state ? <Badge tone={state.tone}>{state.text}</Badge> : undefined}
                  disabled={blocked}
                  note={why}
                />
                {/* At the card's width: the switch's column is too narrow for a sentence. */}
                {why === null && download !== null && <SettingNote>{download}</SettingNote>}
              </SettingGroup>
            )}
            {perCamera && !blocked && (
              <SettingGroup title="Cameras">
                <CamerasList module={module} global={global} devices={devices} />
              </SettingGroup>
            )}
            <ModulesPanelSettings module={module} global={global} />
            {elsewhere.length > 0 && (
              <SettingGroup title="Its settings">
                <ActionLinks label={`Settings of ${module.name}`}>
                  {elsewhere.map(({ contribution, target }) => (
                    <a
                      key={contribution.target}
                      href={`${areaHref('settings')}/${target?.section ?? ''}`}
                      className={styles.link}
                    >
                      {target?.link}
                    </a>
                  ))}
                </ActionLinks>
              </SettingGroup>
            )}
          </div>
        </SectionForm>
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
              label="Delete this module's data"
              destructive
              disabled={module.on || deleting}
              busy={deleting}
              confirmLabel="Delete"
              onConfirm={() => {
                void deleteData();
              }}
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
    </SidePanel>
  );
}

/**
 * What a module costs (1f Task 19): the memory, CPU and accelerator time its manifest declares,
 * marked estimated until they were measured on a box (1f D6b), and its restarts. A figure that is
 * not declared, or that the system does not report, says so.
 */
function ModuleResources({ module }: { module: ModuleInfo }) {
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

/** What the module contributes to its own panel: its machinery and data settings. */
function ModulesPanelSettings({ module, global }: { module: ModuleInfo; global: SettingsScope }) {
  const hasOwn = module.contributes.settings.some(
    (contribution) => contribution.target === 'modules',
  );
  if (!hasOwn) return null;
  return (
    <SettingGroup title="Settings">
      <ModuleSettings target="modules" module={module.id} scope={global} />
    </SettingGroup>
  );
}

/**
 * A module's switch and its own settings, as a settings search shows its card
 * (`module:<id>:modules`): the global value, and what it contributes to its own panel.
 */
export function ModuleSwitchesCard({
  scope,
  module: id,
}: {
  scope: SettingsScope;
  module: string;
}) {
  const { t, i18n } = useTranslation('core');
  const modules = useModules();
  const shown = modules.filter(
    (module) => module.id === id && module.switch !== '' && scope.stored(module.switch),
  );
  if (shown.length === 0) return null;
  return (
    <SettingGroup>
      {shown.map((module) => (
        <OnOffSetting
          key={module.id}
          scope={scope}
          layer="global"
          path={module.switch}
          label={module.name}
          disabled={switchBlocked(module)}
          note={switchWhy(t, i18n.language, module)}
        />
      ))}
      <ModuleSettings target="modules" module={id} scope={scope} />
    </SettingGroup>
  );
}

export interface ModulesSectionProps {
  scope: SettingsScope;
  devices: readonly Device[] | null;
  names: ReadonlyMap<string, string>;
  /** The module whose panel is open, from the address. */
  openId: string | null;
  /** How many camera changes the page holds, for the leave guard. */
  onDirty?: (count: number) => void;
  onSaved?: () => void;
  /** A settings search shows over the page, which stays (hidden) with its edits. */
  searching?: boolean;
}

/**
 * Settings › Modules: the box's modules in a table; a row opens the module's panel, docked beside
 * the table (which narrows) or over the page on a phone. Only the modules the box has are listed;
 * one that is not licensed is listed with that state.
 */
export function ModulesSection({
  scope,
  devices,
  names,
  openId,
  onDirty,
  onSaved,
  searching = false,
}: ModulesSectionProps) {
  const { t } = useTranslation('core');
  const modules = useModules();
  // "Needs models" is read from the library (1f Q7): the box does not report it.
  const { library } = useModelLibrary();
  const phone = useMediaQuery(PHONE_QUERY);
  const open = modules.find((module) => module.id === openId) ?? null;
  const cameraIds = useMemo(() => (devices ?? []).map((device) => device.id), [devices]);
  const tableArea = useRef<HTMLDivElement>(null);
  const lastOpen = useRef<ModuleInfo | null>(null);

  // When the panel closes, the focus goes back to the row of the module it showed.
  useEffect(() => {
    const was = lastOpen.current;
    lastOpen.current = open;
    if (was && !open) {
      const rowButton = Array.from(
        tableArea.current?.querySelectorAll<HTMLButtonElement>('table button') ?? [],
      ).find((button) => button.textContent === was.name);
      rowButton?.focus();
    }
  }, [open]);

  const modalBar = open !== null && phone;
  const saveBar = (variant: 'page' | 'panel') => (
    <LayersSaveBar
      scope={scope}
      names={names}
      places={settingPlaces(modules)}
      ownPaths={sectionPaths('modules', modules)}
      onDirty={onDirty}
      hidden={searching}
      variant={variant}
    />
  );

  const columns: TableColumn<ModuleInfo>[] = [
    { key: 'name', header: 'Module', render: (module) => module.name },
    {
      key: 'cameras',
      header: 'Cameras',
      width: 112,
      wrap: true,
      render: (module) => (
        <CamerasCell module={module} global={scope} cameraIds={cameraIds} library={library} />
      ),
    },
    {
      key: 'licence',
      header: 'Licence',
      width: 104,
      render: (module) => (module.licensed ? LICENCE_WORDS[module.licenceKind] : 'Not licensed'),
    },
    ...(phone
      ? []
      : [
          {
            key: 'runs',
            header: 'Runs on',
            width: 120,
            wrap: true,
            render: (module: ModuleInfo) => runsOn(t, module),
          },
          {
            key: 'version',
            header: 'Version',
            width: 80,
            render: (module: ModuleInfo) => module.version,
          },
        ]),
  ];

  return (
    <CameraScopesProvider
      cameras={cameraIds}
      global={scope}
      ownPaths={moduleSwitches(modules)}
      onSaved={onSaved}
    >
      <div className={open && !phone ? styles.dockedRoom : undefined}>
        <div className={styles.stack}>
          <div ref={tableArea} className={styles.tableWrap}>
            <Table
              label="Modules"
              columns={columns}
              rows={modules}
              rowKey={(module) => module.id}
              empty="This box has no modules."
              selection={{
                columnKey: 'name',
                selectedKey: open?.id ?? null,
                onSelect: (id) => {
                  navigate(moduleHref(id));
                },
              }}
            />
          </div>
        </div>
        {open && (
          <ModulePanel
            key={open.id}
            module={open}
            global={scope}
            devices={devices ?? []}
            library={library}
            modal={phone}
            footer={modalBar ? saveBar('panel') : undefined}
            onClose={() => {
              navigate(moduleHref(), { force: true });
            }}
          />
        )}
      </div>
      {/* Over the page on a phone, the panel holds the bar: the page behind it is inert. */}
      {!modalBar && saveBar('page')}
    </CameraScopesProvider>
  );
}
