import { useState } from 'react';
import type { ModuleInfo, ReindexJob, Tier2Backlog } from '../api/types';
import { PLATES_MODULE } from '../api/mockPhase1f';
import { Badge } from '../components/Badge';
import { Button } from '../components/Button';
import { Callout } from '../components/Callout';
import { CheckboxTree } from '../components/CheckboxTree';
import { Select } from '../components/Select';
import { SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { KeyValueList } from '../components/SidePanel';
import { Switch } from '../components/Switch';
import { Table, type TableColumn } from '../components/Table';
import { TextInput } from '../components/TextInput';
import { BacklogCard } from '../screens/settings/ModulesBudget';
import { ModuleResources } from '../screens/settings/ModulesSection';
import settingStyles from '../screens/settings/settings.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * The tier-2 parts of Settings › Intelligence and › Modules (1f Task 19): each with its right way
 * and a counter-example, drawn by the app's own components (design-system patterns/settings.md,
 * "Budget meters" and "Settings › Modules").
 */

const NOW = Date.parse('2026-11-10T14:00:00Z');
const CAMERAS = ['Gate', 'Yard', 'Dune'];
const NAMES = new Map(CAMERAS.map((name) => [name.toLowerCase(), name]));

const PLATES: ModuleInfo = {
  ...PLATES_MODULE,
  on: true,
  onCameras: CAMERAS.map((name) => name.toLowerCase()),
  state: 'on',
  budget: { memoryMiB: 300, cpuShare: 0.25, gpuSecondsPerHour: 120 },
};

const BACKLOG: Tier2Backlog = {
  rows: CAMERAS.map((name, index) => ({
    camera: name.toLowerCase(),
    module: 'plates',
    queued: { alert: 0, detection: 2 + index, catchup: 0, reindex: 0 },
    oldestAt: new Date(NOW - (25 + index * 10) * 60_000).toISOString(),
    skippedFootageGone: index === 2 ? 1 : 0,
    usedSeconds: 54,
    capSeconds: index === 1 ? 120 : null,
    held: { detection: 2 },
  })),
  hour: { usedSeconds: 640, capSeconds: 600, resumesAt: null },
  tonight: { from: '01:00', to: '06:00', budgetSeconds: 3600, usedSeconds: 0 },
};

const RUN: ReindexJob = {
  id: 'run-1',
  camera: null,
  module: 'plates',
  from: '2026-11-09T14:00:00Z',
  to: '2026-11-10T14:00:00Z',
  state: 'running',
  objectsDone: 20,
  objectsTotal: 40,
  footageGone: 0,
  objectsFailed: 0,
  objectsUnchanged: 0,
  modelVersion: '',
  requestedBy: 'Alex',
  requestedAt: '2026-11-10T14:00:00Z',
};

function runColumns(cancel: 'link' | 'text'): TableColumn<ReindexJob>[] {
  return [
    { key: 'module', header: 'Module', minWidth: 96, render: () => 'Licence plates' },
    { key: 'cameras', header: 'Cameras', width: 104, render: () => 'All cameras' },
    { key: 'progress', header: 'Progress', width: 120, render: () => '20 of 40 tracks' },
    { key: 'state', header: 'State', width: 96, render: () => <Badge>Running</Badge> },
    {
      key: 'cancel',
      header: 'Cancel',
      hideHeader: true,
      width: 80,
      render: () => <Button variant={cancel}>Cancel</Button>,
    },
  ];
}

const KEYFRAME_HINT =
  'Keyframes are far apart on Gate (4 s), so plates are read late. For plates, set keyframes to 1–2 s and turn off the smart codec.';

function CamerasTicked() {
  const [checked, setChecked] = useState<ReadonlySet<string>>(() => new Set(['all', ...CAMERAS]));
  return (
    <CheckboxTree
      label="Cameras Licence plates runs on"
      tickParents
      mixedTicksAll
      items={[
        {
          id: 'all',
          label: 'All cameras',
          children: CAMERAS.map((name) => ({ id: name, label: name })),
        },
      ]}
      checked={checked}
      onChange={setChecked}
    />
  );
}

export function Tier2Specimen() {
  return (
    <>
      <h3 className={styles.sub}>A time of day (ClockSetting)</h3>
      <DoDont
        good={{
          example: (
            <SettingRow label="Night starts">
              <TextInput
                label="Night starts"
                hideLabel
                className={settingStyles.clock}
                defaultValue="1:00 AM"
              />
            </SettingRow>
          ),
          why: 'typed on the box’s clock (12 or 24 hours), as wide as the other values, words that are no time said under it.',
        }}
        bad={{
          example: (
            <SettingRow label="Night starts">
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
          ),
          why: 'a list of 48 half hours in 24-hour words on a 12-hour box.',
        }}
      />

      <h3 className={styles.sub}>Re-analyse footage: the card and its runs</h3>
      <DoDont
        good={{
          example: (
            <SettingGroup
              title="Re-analyse footage"
              description="Licence plates: 30 hours hold results of an older model."
              action={<Button variant="secondary">Re-analyse</Button>}
            >
              <Table
                label="Re-analysis runs"
                columns={runColumns('link')}
                rows={[RUN]}
                rowKey={(run) => run.id}
              />
            </SettingGroup>
          ),
          why: 'the older hours in the card’s description, the action as its button, each run’s progress, state and a Cancel that reads as a live action.',
        }}
        bad={{
          example: (
            <SettingGroup title="Re-analyse footage">
              <KeyValueList
                items={[
                  {
                    key: 'stale',
                    label: 'Licence plates',
                    value: '30 hours hold results of an older model',
                  },
                ]}
              />
              <Table
                label="Re-analysis runs"
                columns={runColumns('text')}
                rows={[RUN]}
                rowKey={(run) => run.id}
              />
              <SettingNote>Started.</SettingNote>
            </SettingGroup>
          ),
          why: 'a fact row orphaned from its card, a Cancel in grey that looks disabled, and "Started." as status text.',
        }}
      />

      <h3 className={styles.sub}>Re-analyse footage: the dialog’s second step</h3>
      <DoDont
        good={{
          example: (
            <div className={styles.panel}>
              <p>Licence plates will read this footage again with its current model.</p>
              <KeyValueList
                items={[
                  { key: 'cameras', label: 'Cameras', value: 'All 3 cameras it is on for' },
                  { key: 'time', label: 'Time', value: 'Nov 9, 2:00 PM to Nov 10, 2:00 PM' },
                  { key: 'footage', label: 'Footage', value: 'About 72 hours' },
                ]}
              />
              <p>Each track read again loses its older results of this module.</p>
              <div className={styles.row}>
                <Button>Back</Button>
                <Button variant="primary">Start</Button>
              </div>
            </div>
          ),
          why: 'what will happen and how much footage, in facts, before Start; a refusal said at its field, a partial start said by name.',
        }}
        bad={{
          example: <Button variant="primary">Re-analyse all footage now</Button>,
          why: 'one click that starts hours of work with no word of what or how much.',
        }}
      />

      <h3 className={styles.sub}>The backlog</h3>
      <DoDont
        good={{
          example: (
            <BacklogCard
              backlog={BACKLOG}
              readAt={NOW}
              names={NAMES}
              modules={[PLATES]}
              phone={false}
            />
          ),
          why: 'a row per camera and module: waiting, held, the oldest as an age, skipped, and the hour against the camera’s own budget; the camera leads to its panel.',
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
              <BacklogCard backlog={BACKLOG} readAt={NOW} names={NAMES} modules={[PLATES]} phone />
            </div>
          ),
          why: 'on a phone, a summary per module and its cameras folded under it.',
        }}
        bad={{
          example: (
            <div className={styles.phoneFrame}>
              {CAMERAS.map((name) => (
                <SettingGroup key={name} title={`${name}, Licence plates`}>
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

      <h3 className={styles.sub}>A module’s resources (Settings › Modules)</h3>
      <DoDont
        good={{
          example: <ModuleResources module={PLATES} />,
          why: 'in its panel: what it declares it costs, estimated until measured, and what the system does not report said so.',
        }}
        bad={{
          example: (
            <Table
              label="Modules"
              columns={[
                { key: 'name', header: 'Module', render: () => 'Licence plates' },
                { key: 'memory', header: 'Memory', width: 80, render: () => '300' },
                { key: 'cpu', header: 'CPU', width: 64, render: () => '0.25' },
                { key: 'restarts', header: 'Restarts', width: 80, render: () => '0' },
              ]}
              rows={[PLATES]}
              rowKey={(one) => one.id}
            />
          ),
          why: 'resource columns in the modules table, bare numbers with no unit, and a 0 for what is not measured.',
        }}
      />

      <h3 className={styles.sub}>Needs models (Settings › Modules)</h3>
      <DoDont
        good={{
          example: (
            <SettingGroup>
              <SettingRow label="Licence plates" badge={<Badge tone="warning">Needs models</Badge>}>
                <Switch label="Licence plates" hideLabel checked onChange={() => undefined} />
              </SettingRow>
              <SettingNote>
                <a className={settingStyles.link} href="#models">
                  Download its models on Intelligence
                </a>
              </SettingNote>
            </SettingGroup>
          ),
          why: 'the box’s state as a badge beside the switch, the way to the models under it at the card’s width; the switch stays usable.',
        }}
        bad={{
          example: (
            <SettingGroup>
              <SettingRow label="Licence plates">
                <Switch
                  label="Licence plates"
                  hideLabel
                  checked={false}
                  disabled
                  onChange={() => undefined}
                />
              </SettingRow>
              <SettingNote>Needs models.</SettingNote>
            </SettingGroup>
          ),
          why: 'a switch disabled for want of models that can only come once it is on, and the state as a note with no way on.',
        }}
      />

      <h3 className={styles.sub}>The keyframe hint (plates)</h3>
      <DoDont
        good={{
          example: (
            <SettingGroup title="Cameras">
              <CamerasTicked />
              <SettingNote>{KEYFRAME_HINT}</SettingNote>
            </SettingGroup>
          ),
          why: 'one quiet line under the cameras, naming the ones whose keyframes are far apart and what to change.',
        }}
        bad={{
          example: (
            <SettingGroup title="Cameras">
              <CamerasTicked />
              <Callout tone="danger">Gate: keyframe interval invalid.</Callout>
            </SettingGroup>
          ),
          why: 'an alarm for a camera that still works, with no figure and no fix.',
        }}
      />
    </>
  );
}
