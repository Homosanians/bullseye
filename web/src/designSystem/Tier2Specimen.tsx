import { useEffect, useState, type ReactNode } from 'react';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext, useApi } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { DETECTION_MODULE } from '../api/mockPhase1f';
import { settingDefault } from '../api/settingDefaults';
import type { ModuleInfo, ReindexStale, Tier2Backlog } from '../api/types';
import { Button } from '../components/Button';
import { NumberField } from '../components/NumberField';
import { Select } from '../components/Select';
import { CompactRows, SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { KeyValueList } from '../components/SidePanel';
import { Switch } from '../components/Switch';
import { Table } from '../components/Table';
import { ClockSetting } from '../screens/settings/fields';
import { BacklogCard, BudgetCard, HourlyBudgetSetting } from '../screens/settings/ModulesBudget';
import { ModuleResources, ModuleSwitch } from '../screens/settings/ModuleTab';
import { ReindexCard, ReindexConfirm, RUNS_PAGE } from '../screens/settings/Reindex';
import { BUDGET_PATHS } from '../screens/settings/sections';
import { useSettingsScope, type SettingsScope } from '../screens/settings/useSettingsScope';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * The analysis budget and re-analysis (1f Task 19) on the design-system page: each piece drawn by
 * its real component on a mock box, beside its counter-example. The module is made up ("Demo
 * module"): the core names no module (ModuleIsolationTests); a module's own hint is its specimen.
 */

const NOW = Date.now();
const HOUR_MS = 3_600_000;
const CAMERAS = ['gate', 'yard', 'dune'];
const NAMES = new Map([
  ['gate', 'Gate'],
  ['yard', 'Yard'],
  ['dune', 'Dune'],
]);

/** A module of recorded footage that is on, as `GET modules` would list it. */
const DEMO: ModuleInfo = {
  ...DETECTION_MODULE,
  id: 'demo',
  name: 'Demo module',
  on: true,
  onCameras: CAMERAS,
  state: 'on',
  switch: 'detection.enabled',
  switchScopes: ['global'],
  settings: [],
  screens: [],
  searchFilters: [],
  eventKinds: [],
  tables: [],
  contributes: { settings: [] },
  models: ['demo_detect', 'demo_read'],
  budget: { memoryMiB: 300, cpuShare: 0.25, gpuSecondsPerHour: 120 },
  measured: false,
};

/**
 * The mock box of the specimens, made when the page draws them: its modules list the demo module,
 * whose switch (`detection.enabled`) is on, more finished runs of it than a page shows (so Load
 * more is there), and the newest run going.
 */
async function demoBox() {
  const api = createApiClient({ fetch: createMockControlPlane(NOW, { modules: [DEMO] }).fetch });
  await api.updateSettings({ values: { [DEMO.switch]: true } });
  const span = {
    module: DEMO.id,
    allCameras: true,
    from: new Date(NOW - 24 * HOUR_MS).toISOString(),
    to: new Date(NOW).toISOString(),
  };
  for (let index = 0; index <= RUNS_PAGE; index++) {
    await api.cancelReindex((await api.startReindex(span)).id);
  }
  await api.startReindex(span);
  return api;
}

/** The tonight's window starts tomorrow at 01:00 in this browser's zone: "Work resumes tomorrow at …". */
const TOMORROW_ONE = (() => {
  const at = new Date(NOW);
  at.setDate(at.getDate() + 1);
  at.setHours(1, 0, 0, 0);
  return at.toISOString();
})();

const BACKLOG: Tier2Backlog = {
  rows: CAMERAS.map((camera, index) => ({
    camera,
    module: DEMO.id,
    queued: { alert: 0, detection: 2 + index, catchup: 0, reindex: 0 },
    oldestAt: new Date(NOW - (25 + index * 10) * 60_000).toISOString(),
    skippedFootageGone: index === 2 ? 1 : 0,
    usedSeconds: 210,
    capSeconds: index === 1 ? 120 : null,
    held: { detection: 2 },
  })),
  hour: { usedSeconds: 640, capSeconds: 600, resumesAt: TOMORROW_ONE },
  tonight: { from: '01:00', to: '06:00', budgetSeconds: 3600, usedSeconds: 0 },
};

const STALE: readonly ReindexStale[] = [
  { module: DEMO.id, model: 'demo-v2', modelVersion: '2', hours: 30, cameras: [] },
];

/** The global layer and the gate's own layer of the mock box, read as the settings pages read them. */
function useScopes(): { global: SettingsScope; camera: SettingsScope } {
  const api = useApi();
  const global = useSettingsScope({
    layer: 'global',
    load: () => api.getSettings(),
    update: (request) => api.updateSettings(request),
    ownPaths: [...BUDGET_PATHS, 'detection.enabled'],
    inheritedValue: settingDefault,
  });
  const camera = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings('gate'),
    update: (request) => api.updateCameraSettings('gate', request),
    ownPaths: ['analysis.tier2_hourly_seconds'],
    inheritedValue: (path) => global.stored(path)?.value,
  });
  return { global, camera };
}

function Sub({ children }: { children: ReactNode }) {
  return <h3 className={styles.sub}>{children}</h3>;
}

function Specimens() {
  const { global, camera } = useScopes();
  const [minutes, setMinutes] = useState('10');
  if (global.settings === null || camera.settings === null) return null;
  return (
    <>
      <Sub>The analysis budget (BudgetCard)</Sub>
      <DoDont
        stacked
        good={{
          example: <BudgetCard scope={global} backlog={BACKLOG} readAt={NOW} />,
          why: 'used and left in the budget’s unit, past it its own segment and the budget’s line, what waits and when it resumes ("tomorrow at"), then the settings.',
        }}
        bad={{
          example: (
            <SettingGroup title="Analysis budget">
              <SettingNote>Budget exceeded.</SettingNote>
            </SettingGroup>
          ),
          why: 'a status line with no figures, no time, and the settings somewhere else.',
        }}
      />

      <Sub>A time of day (ClockSetting)</Sub>
      <DoDont
        good={{
          example: (
            <SettingGroup>
              <CompactRows value>
                <ClockSetting
                  scope={global}
                  layer="global"
                  path="analysis.overnight_from"
                  label="Night starts"
                />
              </CompactRows>
            </SettingGroup>
          ),
          why: 'typed on the server’s clock (12 or 24 hours), as wide as the other values; words that are no time said under it.',
        }}
        bad={{
          example: (
            <SettingGroup>
              <CompactRows value>
                <SettingRow kind="choice" summary="01:00" label="Night starts">
                  <Select
                    label="Night starts"
                    hideLabel
                    options={['00:00', '00:30', '01:00', '01:30'].map((value) => ({
                      value,
                      label: value,
                    }))}
                    value="01:00"
                    onChange={() => undefined}
                  />
                </SettingRow>
              </CompactRows>
            </SettingGroup>
          ),
          why: 'a list of 48 half hours in 24-hour words on a server set to a 12-hour clock.',
        }}
      />

      <Sub>A camera’s own hourly budget (HourlyBudgetSetting, camera panel)</Sub>
      <DoDont
        good={{
          example: (
            <SettingGroup title="Detection">
              <CompactRows value>
                <HourlyBudgetSetting scope={camera} layer="camera" />
              </CompactRows>
            </SettingGroup>
          ),
          why: 'the same row as the global one, on the camera’s layer: its mark and reset say whose value it is; shown while a module of footage is on for this camera.',
        }}
        bad={{
          example: (
            <SettingGroup title="Detection">
              <SettingRow label="Camera seconds per hour">
                <NumberField
                  label="Camera seconds per hour"
                  hideLabel
                  value="3600"
                  unit="s"
                  onChange={() => undefined}
                />
              </SettingRow>
            </SettingGroup>
          ),
          why: 'a second field of its own words and a fixed unit, with no way back to the global value.',
        }}
      />

      <Sub>The backlog (BacklogCard)</Sub>
      <DoDont
        stacked
        good={{
          example: (
            <BacklogCard
              backlog={BACKLOG}
              readAt={NOW}
              names={NAMES}
              modules={[DEMO]}
              phone={false}
            />
          ),
          why: 'a row per camera and module, the full width: waiting, held, the oldest as an age, skipped, the hour against the camera’s own budget; the camera leads to its panel.',
        }}
        bad={{
          example: <SettingNote>9 jobs are waiting.</SettingNote>,
          why: 'one total: which camera waits, and since when, is lost.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.phoneFrame}>
              <BacklogCard backlog={BACKLOG} readAt={NOW} names={NAMES} modules={[DEMO]} phone />
            </div>
          ),
          why: 'on a phone, a summary per module, its cameras folded under it.',
        }}
        bad={{
          example: (
            <div className={styles.phoneFrame}>
              {CAMERAS.map((id) => (
                <SettingGroup key={id} title={`${NAMES.get(id) ?? id}, Demo module`}>
                  <KeyValueList
                    items={[
                      { key: 'waiting', label: 'Waiting', value: '2' },
                      { key: 'oldest', label: 'Oldest', value: '25 min' },
                    ]}
                  />
                </SettingGroup>
              ))}
            </div>
          ),
          why: 'a card per camera: ten stacked cards to scroll past.',
        }}
      />

      <Sub>Re-analyse footage (ReindexCard)</Sub>
      <DoDont
        stacked
        good={{
          example: (
            <ReindexCard
              modules={[DEMO]}
              names={NAMES}
              stale={STALE}
              phone={false}
              onRunDone={() => undefined}
            />
          ),
          why: 'the older hours in the card’s description, the action as its button, the runs still going first and the finished newest first, ten at a time with Load more under them, each run’s progress and state, and Cancel as a live link.',
        }}
        bad={{
          example: (
            <SettingGroup title="Re-analyse footage">
              <KeyValueList
                items={[
                  {
                    key: 'stale',
                    label: 'Demo module',
                    value: '30 hours hold results of an older model',
                  },
                ]}
              />
              <Table
                label="Re-analysis runs"
                columns={[
                  { key: 'module', header: 'Module', render: () => 'Demo module' },
                  { key: 'state', header: 'State', width: 96, render: () => 'Running' },
                  {
                    key: 'cancel',
                    header: 'Cancel',
                    hideHeader: true,
                    width: 80,
                    render: () => <Button variant="text">Cancel</Button>,
                  },
                ]}
                rows={[DEMO]}
                rowKey={(one) => one.id}
              />
              <SettingNote>Started.</SettingNote>
            </SettingGroup>
          ),
          why: 'a fact row orphaned from its card, a Cancel in grey that looks disabled, and "Started." as status text.',
        }}
      />

      <Sub>Re-analyse footage: the dialog’s second step (ReindexConfirm)</Sub>
      <DoDont
        good={{
          example: (
            <div className={styles.panel}>
              <ReindexConfirm
                module="Demo module"
                cameras="All 3 cameras it is on for"
                span="Yesterday 14:00 to today 14:00"
                hours={72}
                busy={false}
                failure={null}
                onBack={() => undefined}
                onStart={() => undefined}
              />
            </div>
          ),
          why: 'what will happen and how much footage, as facts, before Start; Start busy until Bullseye answers.',
        }}
        bad={{
          example: <Button variant="primary">Re-analyse all footage now</Button>,
          why: 'one click that starts hours of work with no word of what or how much.',
        }}
      />

      <Sub>A module’s switch while it needs models (ModuleSwitch, a module's tab)</Sub>
      <DoDont
        good={{
          example: (
            <div className={styles.phoneFrame}>
              <CompactRows value>
                <ModuleSwitch
                  module={{ ...DEMO, state: 'needs_models' }}
                  global={global}
                  devices={[]}
                />
              </CompactRows>
            </div>
          ),
          why: 'the module’s state as a badge beside the switch, the way to the models under it at the card’s width; the switch stays usable.',
        }}
        bad={{
          example: (
            <div className={styles.phoneFrame}>
              <SettingGroup>
                <CompactRows value>
                  <SettingRow label="Demo module">
                    <Switch
                      label="Demo module"
                      hideLabel
                      checked={false}
                      disabled
                      onChange={() => undefined}
                    />
                  </SettingRow>
                </CompactRows>
                <SettingNote>Needs models.</SettingNote>
              </SettingGroup>
            </div>
          ),
          why: 'a switch disabled for want of models that can only come once it is on, and the state as a note with no way on.',
        }}
      />

      <Sub>A module’s switch while it is not available yet (ModuleSwitch, a module's tab)</Sub>
      <DoDont
        good={{
          example: (
            <div className={styles.phoneFrame}>
              <CompactRows value>
                <ModuleSwitch
                  module={{
                    ...DEMO,
                    on: false,
                    state: 'unavailable',
                    switch: 'detection.keep_weak',
                  }}
                  global={global}
                  devices={[]}
                />
              </CompactRows>
            </div>
          ),
          why: 'the catalogue has no model of a task it needs: “Coming later” beside a switch that cannot be turned on, why in one line, and no way to models that do not exist.',
        }}
        bad={{
          example: (
            <div className={styles.phoneFrame}>
              <CompactRows value>
                <ModuleSwitch
                  module={{ ...DEMO, state: 'needs_models', switch: 'detection.keep_weak' }}
                  global={global}
                  devices={[]}
                />
              </CompactRows>
            </div>
          ),
          why: '“Needs models” with a download link for a module whose models no catalogue has: the link leads nowhere.',
        }}
      />

      <Sub>A module’s resources (ModuleResources, a module's tab)</Sub>
      <DoDont
        good={{
          example: <ModuleResources module={DEMO} />,
          why: 'in its panel: what it declares it costs, estimated until measured, and what the system does not report said so.',
        }}
        bad={{
          example: (
            <Table
              label="Modules"
              columns={[
                { key: 'name', header: 'Module', render: () => 'Demo module' },
                { key: 'memory', header: 'Memory', width: 80, render: () => '300' },
                { key: 'cpu', header: 'CPU', width: 64, render: () => '0.25' },
                { key: 'restarts', header: 'Restarts', width: 80, render: () => '0' },
              ]}
              rows={[DEMO]}
              rowKey={(one) => one.id}
            />
          ),
          why: 'resource columns in the modules table, bare numbers with no unit, and a 0 for what is not measured.',
        }}
      />

      <Sub>A row in a side panel (SidePanel makes its rows compact)</Sub>
      <DoDont
        good={{
          example: (
            <div className={`${styles.panelFrame} ${styles.panel}`}>
              <CompactRows value>
                <SettingRow label="Hourly budget">
                  <NumberField
                    label="Hourly budget"
                    hideLabel
                    value={minutes}
                    unit="min"
                    onChange={setMinutes}
                  />
                </SettingRow>
              </CompactRows>
            </div>
          ),
          why: 'in a panel the label is left and the control at the right end of its line, inside the panel’s edge.',
        }}
        bad={{
          example: (
            <div className={`${styles.panelFrame} ${styles.panel}`}>
              <SettingRow label="Hourly budget">
                <NumberField
                  label="Hourly budget"
                  hideLabel
                  value={minutes}
                  unit="min"
                  onChange={setMinutes}
                />
              </SettingRow>
            </div>
          ),
          why: 'the page’s wide label column in a narrow panel: the control is pushed past its edge.',
        }}
      />
    </>
  );
}

/** The specimens, on their own mock box, made once the page draws them. */
export function Tier2Specimen() {
  const [api, setApi] = useState<ApiClient | null>(null);
  useEffect(() => {
    let current = true;
    void demoBox().then((made) => {
      if (current) setApi(made);
    });
    return () => {
      current = false;
    };
  }, []);
  if (api === null) return null;
  return (
    <ApiContext value={api}>
      <Specimens />
    </ApiContext>
  );
}
