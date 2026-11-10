import { useState, type ReactNode } from 'react';
import { MOCK_PLATE_READS, PLATES_MODULE as PLATES_MODULE_INFO } from '../../api/mockPhase1f';
import type { ModuleInfo, PlateRead, ReindexJob, Tier2Backlog } from '../../api/types';
import { Callout } from '../../components/Callout';
import { CheckboxTree } from '../../components/CheckboxTree';
import { Select } from '../../components/Select';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { Switch } from '../../components/Switch';
import { Table, type TableColumn } from '../../components/Table';
import { TextInput } from '../../components/TextInput';
import dsStyles from '../../designSystem/designSystem.module.css';
import { BacklogCard } from '../../screens/settings/ModulesBudget';
import { ModuleResources } from '../../screens/settings/ModulesSection';
import settingStyles from '../../screens/settings/settings.module.css';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { DoDont } from '../../designSystem/DoDont';
import { PlateReadRow } from './PlateReadRow';
import styles from './plates.module.css';

/*
 * The licence plates module's specimens on the design-system page (design-system/components.md ›
 * Plate reads, Add to list): drawn by its own code from the mock's made-up reads, found by the page
 * by file so the core names no module. Development-only words, as the page's own are: the i18n
 * ratchet leaves `modules/<id>/specimens.tsx` out by name.
 */

/** A specimen block of the design-system page: its anchor, title, rule and drawing. */
export interface Specimen {
  id: string;
  title: string;
  rule: string;
  draw: () => ReactNode;
}

const NOW = Date.parse('2026-11-10T09:30:00Z');

/** The mock's made-up reads as the reads list draws them. */
function specimenReads(): PlateRead[] {
  // All four: an older read (no format), an unknown-format one and a Russian one (generated text).
  return MOCK_PLATE_READS.map((read, index) => ({
    id: read.id,
    objectId: `object-${read.id}`,
    camera: read.camera,
    at: new Date(NOW - read.minutesAgo * 60_000).toISOString(),
    text: read.text,
    confidence: read.confidence,
    lists: index === 0 ? [{ id: 'list-staff', name: 'Staff' }] : [],
    vehicle: index === 0 ? { id: 'vehicle-van', name: 'Grey van' } : null,
    cropUrl: `api/v1/plates/reads/${read.id}/crop`,
    contextUrl: `api/v1/plates/reads/${read.id}/context`,
    cropKept: true,
    low: read.low,
    match: index === 2 ? 'similar' : null,
    format: read.format ?? null,
    country: read.country ?? null,
  }));
}

const CAMERAS: Readonly<Record<string, string>> = { gate: 'Gate', dune: 'Dune' };

/** Words on a row in place of a drawn one: the Don't of a rule. */
function Said({ lines }: { lines: readonly string[] }) {
  return (
    <ul className={styles.reads}>
      {lines.map((line) => (
        <li key={line} className={styles.read}>
          {line}
        </li>
      ))}
    </ul>
  );
}

function ReadsSpecimen() {
  return (
    <div>
      <ul className={styles.reads} aria-label="Recent reads (specimen)">
        {specimenReads().map((read) => (
          <PlateReadRow
            key={read.id}
            read={read}
            cameraName={CAMERAS[read.camera] ?? read.camera}
            me={null}
            onAddToList={() => undefined}
          />
        ))}
      </ul>
      <DoDont
        good={{
          example: (
            <span className={styles.on}>
              <Badge tone="warning">Unsure</Badge>
              <span className={styles.meta}>Sure</span>
            </span>
          ),
          why: 'the confidence in a word: Unsure marked for a read below the confidence setting, Sure plain.',
        }}
        bad={{
          example: <Said lines={['ZZ1001 96 %', 'XQ5507 42 % (red)']} />,
          why: 'a percentage, and a colour that says what a word should (owner: words only).',
        }}
      />
      <DoDont
        good={{
          example: (
            <span className={styles.what}>
              <span className={styles.meta}>Russia</span>
              <span className={styles.meta}>Unknown format</span>
            </span>
          ),
          why: "the plate format in words on its own muted line: the country's name in the user's language, or Unknown format; nothing for a read stored before formats.",
        }}
        bad={{
          example: (
            <Said
              lines={[
                'X000XX00 (a flag), RU 88 %',
                'XQ5507 unknown 42 %',
                'Gate, 09:25 and Russia joined by a middle dot',
              ]}
            />
          ),
          why: 'a flag, a country code or a confidence percentage for the format, and a middle dot as a separator (owner: words only).',
        }}
      />
      <DoDont
        good={{
          example: (
            <span className={styles.on}>
              <Badge tone="neutral">Staff</Badge>
              <Button variant="link">Add to list</Button>
            </span>
          ),
          why: "a read's lists as neutral badges, and an administrator's Add to list as the row's link.",
        }}
        bad={{
          example: (
            <Said lines={['Staff (green chip), Blacklist (red chip), + (an icon without words)']} />
          ),
          why: 'a colour per list, and an unnamed icon for the action.',
        }}
      />
    </div>
  );
}

function AddToListSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <Said
            lines={[
              'List: Staff, or New list… with its name under it',
              '[Add] busy while the box answers; the dialog closes when it is done',
              'A new list made before a refused Add stays chosen: the next Add uses it',
            ]}
          />
        ),
        why: 'the one shared dialog (AddToListDialog), its save state on its button.',
      }}
      bad={{
        example: (
          <Said lines={['Added to Staff ✓ (a line under the form, the dialog left open)']} />
        ),
        why: 'a status line for a save (save state on the button).',
      }}
    />
  );
}

/*
 * The tier-2 parts of Settings › Intelligence and › Modules (1f Task 19): each with its right way
 * and a counter-example, drawn by the app's own components (design-system patterns/settings.md,
 * "Budget meters" and "Settings › Modules").
 */

const TIER2_NOW = Date.parse('2026-11-10T14:00:00Z');
const TIER2_CAMERAS = ['Gate', 'Yard', 'Dune'];
const NAMES = new Map(TIER2_CAMERAS.map((name) => [name.toLowerCase(), name]));

const PLATES: ModuleInfo = {
  ...PLATES_MODULE_INFO,
  on: true,
  onCameras: TIER2_CAMERAS.map((name) => name.toLowerCase()),
  state: 'on',
  budget: { memoryMiB: 300, cpuShare: 0.25, gpuSecondsPerHour: 120 },
};

const BACKLOG: Tier2Backlog = {
  rows: TIER2_CAMERAS.map((name, index) => ({
    camera: name.toLowerCase(),
    module: 'plates',
    queued: { alert: 0, detection: 2 + index, catchup: 0, reindex: 0 },
    oldestAt: new Date(TIER2_NOW - (25 + index * 10) * 60_000).toISOString(),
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
  const [checked, setChecked] = useState<ReadonlySet<string>>(
    () => new Set(['all', ...TIER2_CAMERAS]),
  );
  return (
    <CheckboxTree
      label="Cameras Licence plates runs on"
      tickParents
      mixedTicksAll
      items={[
        {
          id: 'all',
          label: 'All cameras',
          children: TIER2_CAMERAS.map((name) => ({ id: name, label: name })),
        },
      ]}
      checked={checked}
      onChange={setChecked}
    />
  );
}

function Tier2Specimen() {
  return (
    <>
      <h3 className={dsStyles.sub}>A time of day (ClockSetting)</h3>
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

      <h3 className={dsStyles.sub}>Re-analyse footage: the card and its runs</h3>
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

      <h3 className={dsStyles.sub}>Re-analyse footage: the dialog’s second step</h3>
      <DoDont
        good={{
          example: (
            <div className={dsStyles.panel}>
              <p>Licence plates will read this footage again with its current model.</p>
              <KeyValueList
                items={[
                  { key: 'cameras', label: 'Cameras', value: 'All 3 cameras it is on for' },
                  { key: 'time', label: 'Time', value: 'Nov 9, 2:00 PM to Nov 10, 2:00 PM' },
                  { key: 'footage', label: 'Footage', value: 'About 72 hours' },
                ]}
              />
              <p>Each track read again loses its older results of this module.</p>
              <div className={dsStyles.row}>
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

      <h3 className={dsStyles.sub}>The backlog</h3>
      <DoDont
        good={{
          example: (
            <BacklogCard
              backlog={BACKLOG}
              readAt={TIER2_NOW}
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
            <div className={dsStyles.phoneFrame}>
              <BacklogCard
                backlog={BACKLOG}
                readAt={TIER2_NOW}
                names={NAMES}
                modules={[PLATES]}
                phone
              />
            </div>
          ),
          why: 'on a phone, a summary per module and its cameras folded under it.',
        }}
        bad={{
          example: (
            <div className={dsStyles.phoneFrame}>
              {TIER2_CAMERAS.map((name) => (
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

      <h3 className={dsStyles.sub}>A module’s resources (Settings › Modules)</h3>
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

      <h3 className={dsStyles.sub}>Needs models (Settings › Modules)</h3>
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

      <h3 className={dsStyles.sub}>The keyframe hint (plates)</h3>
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

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'plate-reads',
    title: 'Plate reads',
    rule: "The Plates screen's Recent reads (1f Task 17): one row per read, never a wide table, so a phone never scrolls sideways. The plate's crop in its own 4 by 1 slot (StillImage aspect), the text as read in the mono face, the camera and the time, the plate format in words on its own muted line (the country's name in the user's language, Unknown format for a read that fits no enabled format, nothing for a read stored before formats; never a flag, a code or a percentage), how a search matched in words (Similar characters, One character off), the confidence in a word, the lists as neutral badges and the known vehicle's name. The row is a link that plays its moment from the box's lead-in.",
    draw: () => <ReadsSpecimen />,
  },
  {
    id: 'add-to-list',
    title: 'Add to list',
    rule: 'Anything a module reads (a plate now, a face in 1h) goes on a list through one dialog (AddToListDialog, web/src/components): the lists there are, or a new one by name. Add is busy until the box answers and the dialog closes on success; a refused name is said under its field, any other refusal marked on Add.',
    draw: () => <AddToListSpecimen />,
  },
  {
    id: 'tier2',
    title: 'Analysis budget and re-analysis',
    rule: "Settings › Intelligence, while a module of recorded footage is on (1f Task 19): the budget as meters of used and left, the backlog per camera and module, and re-analysing footage in a card with its runs and a two-step dialog. A module's own state, resources and hints stay in its panel on Settings › Modules (patterns/settings.md, Budget meters). Drawn here with plates, the one module of footage in 1f.",
    draw: () => <Tier2Specimen />,
  },
];
