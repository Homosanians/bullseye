import {
  Activity,
  Clock,
  Film,
  FlaskConical,
  Info,
  LayoutGrid,
  List,
  SlidersHorizontal,
  Video,
} from 'lucide-react';
import { useState } from 'react';
import { ActionLinks, StatusText } from '../components/ActionLinks';
import { Badge } from '../components/Badge';
import { Button } from '../components/Button';
import { Callout } from '../components/Callout';
import { Checkbox } from '../components/Checkbox';
import { CheckboxTree } from '../components/CheckboxTree';
import { FilterColumn, FilterGroup } from '../components/FilterColumn';
import { Icon } from '../components/Icon';
import { Readings, SoftLink } from '../components/Readings';
import { SearchField } from '../components/SearchField';
import { ChipInput } from '../components/ChipInput';
import { Collapsible } from '../components/Collapsible';
import { ConfirmAction } from '../components/ConfirmDialog';
import { InfoTip } from '../components/InfoTip';
import { NumberField } from '../components/NumberField';
import { RadioGroup } from '../components/Radio';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { SettingGroup, SettingNote, SettingRow, SettingSubheading } from '../components/SettingRow';
import { Severity } from '../components/Severity';
import { KeyValueList, SidePanel } from '../components/SidePanel';
import { Slider } from '../components/Slider';
import { Switch } from '../components/Switch';
import { TabPanel, Tabs } from '../components/Tabs';
import { UsageBar } from '../components/UsageBar';
import { areaHref } from './areas';
import { formatBytes } from './settings/sections';
import { RetentionGrid } from './settings/RetentionGridView';
import { presetGrid, presetName, type GridState } from './settings/retentionGrid';
import { useRetentionGridEdit } from './settings/retentionGridEdit';
import { cellNumbers, keptEstimates } from './settings/retentionNumbers';
import { RetentionTimeline } from './settings/RetentionTimeline';
import styles from './screens.module.css';

const ENCODINGS = [
  { value: 'h264', label: 'H.264' },
  { value: 'h265', label: 'H.265' },
] as const;
const CUSTOM_GRID: GridState = {
  strategy: 'space',
  regularKept: true,
  cells: {
    regularHigh: { kind: 'upTo', hours: 24 },
    regularLow: { kind: 'upTo', hours: 336 },
    eventHigh: { kind: 'upTo', hours: 720 },
    eventLow: { kind: 'space' },
  },
};

const ZERO_GRID: GridState = {
  ...CUSTOM_GRID,
  cells: { ...CUSTOM_GRID.cells, regularHigh: { kind: 'upTo', hours: 0 } },
};

/** One retention grid driven as a screen drives it: a valid edit is its draft, a refused one is held. */
function RetentionGridDemo({ start }: { start: GridState }) {
  const [drafted, setDrafted] = useState(start);
  const edit = useRetentionGridEdit({
    saved: start,
    drafted,
    onEdit: (report) => {
      if (!report.blocked) setDrafted(report.grid);
    },
  });
  // The one source of the numbers (look C, Task 7): 4 days of HQ and 14 of LQ fit, events reach 7 and 9 days.
  const numbers = cellNumbers(
    edit.grid,
    {
      mode: 'share',
      main: { regular: 4, regularOff: 5, events: 7 },
      sub: { regular: 14, regularOff: 15, events: 9 },
    },
    { regular: { high: 4, low: 6 }, events: { high: 2, low: 3 } },
    null,
  );
  return (
    <RetentionGrid
      grid={edit.grid}
      estimates={keptEstimates(edit.grid, numbers)}
      presets
      onChange={edit.change}
      custom={edit.custom}
      header={<RetentionTimeline numbers={numbers} />}
    />
  );
}

/** The retention grid (retention grid plan, Task 5): the three presets, Custom, and a cell in error. */
function RetentionGrids() {
  return (
    <section
      id="retention-grid"
      style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-group)' }}
    >
      <SettingGroup title={presetName('standard')}>
        <RetentionGridDemo start={presetGrid('standard')} />
      </SettingGroup>
      <SettingGroup title={presetName('eventsOnly')}>
        <RetentionGridDemo start={presetGrid('eventsOnly')} />
      </SettingGroup>
      <SettingGroup title={presetName('saver')}>
        <RetentionGridDemo start={presetGrid('saver')} />
      </SettingGroup>
      <SettingGroup title={presetName('custom')}>
        <RetentionGridDemo start={CUSTOM_GRID} />
      </SettingGroup>
      <SettingGroup>
        <RetentionGridDemo start={ZERO_GRID} />
      </SettingGroup>
    </section>
  );
}

/**
 * The settings-area components (Task 42) and the list and panel parts of Devices (Task 43) on one page, at `#/gallery/settings`: a development
 * page next to design-system/index.html. It is apart from `#/gallery`, whose names the e2e
 * dimension check looks up.
 */
export function SettingsGallery() {
  const [tab, setTab] = useState<'updates' | 'backups' | 'storage'>('backups');
  const [tiered, setTiered] = useState(true);
  const [days, setDays] = useState('30');
  const [schedule, setSchedule] = useState('custom');
  const [scope, setScope] = useState('custom');
  const [groups, setGroups] = useState(['Night shift']);
  const [sensitivity, setSensitivity] = useState(40);
  const [checked, setChecked] = useState(new Set(['playback', 'download']));
  const [panelOpen, setPanelOpen] = useState(false);
  const [panelTab, setPanelTab] = useState<'overview' | 'activity' | 'settings'>('overview');
  const [filtersOpen, setFiltersOpen] = useState(true);
  const [statuses, setStatuses] = useState<string[]>(['online']);
  const [view, setView] = useState<'list' | 'grid'>('list');

  return (
    <div className={styles.page}>
      <p>
        <a href={areaHref('gallery')}>Base components</a>
      </p>
      <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-4)' }}>
        <RetentionGrids />
        <Tabs
          label="Example sections"
          idBase="gallery-tabs"
          tabs={[
            { value: 'updates', label: 'Updates' },
            { value: 'backups', label: 'Backups' },
            { value: 'storage', label: 'Storage' },
          ]}
          value={tab}
          onChange={setTab}
        />
        <TabPanel idBase="gallery-tabs" value={tab}>
          <SettingGroup
            title="Setting rows"
            action={<Button variant="link">Restore defaults</Button>}
          >
            <SettingRow label="Automatic backups" info="A copy of the settings each week.">
              {(ids) => <Checkbox id={ids.controlId} label="Weekly" defaultChecked />}
            </SettingRow>
            <SettingRow label="Last backup" labelFor="group">
              <ActionLinks divided={false}>
                <StatusText tone="muted">Oct 9 at 8:54 AM</StatusText>
                <Button variant="link">Back up now</Button>
              </ActionLinks>
              <ActionLinks divided={false}>
                <Button variant="link">Download</Button>
                <ConfirmAction
                  label="Restore"
                  confirmLabel="Restore"
                  destructive
                  onConfirm={() => undefined}
                >
                  The current settings are replaced by the backup.
                </ConfirmAction>
              </ActionLinks>
            </SettingRow>
            <SettingRow
              label="High quality for fewer days"
              labelFor="group"
              info={
                <>
                  <p>Keeps the main stream for fewer days than the sub stream.</p>
                  <p>The newest days stay in full quality.</p>
                </>
              }
              reset={{
                text: 'Reset to default: 30 days',
                name: 'Reset High quality for fewer days to default: 30 days',
                onReset: () => undefined,
              }}
            >
              <Switch
                label="High quality for fewer days"
                hideLabel
                checked={tiered}
                onChange={setTiered}
              />
            </SettingRow>
            {tiered && (
              <SettingRow label="High-quality days">
                {(ids) => (
                  <NumberField
                    id={ids.controlId}
                    label="High-quality days"
                    externalLabel
                    unit="days"
                    min={1}
                    value={days}
                    onChange={setDays}
                  />
                )}
              </SettingRow>
            )}
            <SettingRow label="Schedule" labelFor="group">
              <SegmentedControl
                label="Schedule kind"
                options={[
                  { value: 'always', label: 'All day' },
                  { value: 'custom', label: 'Custom' },
                ]}
                value={schedule}
                onChange={setSchedule}
              />
            </SettingRow>
            {schedule === 'custom' && (
              <SettingRow kind="block" label="Who" labelFor="group">
                <RadioGroup
                  label="Who"
                  options={[
                    { value: 'everyone', label: 'Everyone' },
                    { value: 'custom', label: 'Chosen groups' },
                  ]}
                  value={scope}
                  onChange={setScope}
                />
                {scope === 'custom' && (
                  <ChipInput label="Groups" hideLabel values={groups} onChange={setGroups} />
                )}
              </SettingRow>
            )}
            <SettingSubheading>Advanced</SettingSubheading>
            <SettingRow
              kind="slider"
              summary={`${String(sensitivity)} %`}
              label="Detection sensitivity"
              badge={<Badge icon={FlaskConical}>Beta</Badge>}
            >
              <Slider
                label="Detection sensitivity"
                layout="inline"
                value={sensitivity}
                onChange={setSensitivity}
                formatValue={(value) => `${value} %`}
              />
            </SettingRow>
            <SettingRow
              kind="choice"
              summary={ENCODINGS[0].label}
              label="Stream encoding"
              labelFor="group"
            >
              <Select label="Encoding" variant="filled" options={ENCODINGS} />
            </SettingRow>
          </SettingGroup>
        </TabPanel>
        <SettingNote>
          A setting note: secondary text between cards, spaced by the page&apos;s one gap.
        </SettingNote>

        <Callout action={<Button variant="link">Open storage</Button>}>
          The space limit holds about 41 days of footage.
        </Callout>
        <Callout tone="warning">That is fewer than the 60 days asked for.</Callout>
        <Callout tone="danger">The disk cannot be written to.</Callout>

        <SettingGroup title="Usage">
          <div style={{ padding: 'var(--space-3) 0' }}>
            <UsageBar
              label="Example volume"
              format={formatBytes}
              segments={[
                {
                  key: 'r',
                  label: 'Recordings',
                  value: 1.2e12,
                  color: 'var(--color-usage-recordings)',
                },
                {
                  key: 'f',
                  label: 'Free under the limit',
                  value: 2.4e12,
                  color: 'var(--color-usage-free)',
                },
                {
                  key: 'b',
                  label: 'Kept free by the limit',
                  value: 0.4e12,
                  color: 'var(--color-usage-beyond)',
                  hatched: true,
                },
              ]}
              marker={{ value: 3.6e12, label: 'Space limit' }}
            />
          </div>
        </SettingGroup>

        <SettingGroup title="Marks">
          <div
            style={{
              display: 'flex',
              gap: 'var(--space-6)',
              alignItems: 'center',
              padding: 'var(--space-3) 0',
            }}
          >
            <Severity level={1} />
            <Severity level={2} />
            <Severity level={3} />
            <Severity level={4} />
            <StatusText tone="success">Excellent</StatusText>
            <StatusText tone="warning">Connecting</StatusText>
            <StatusText tone="danger">Offline</StatusText>
            <InfoTip about="Marks">Severity in four segments, status in words and colour.</InfoTip>
          </div>
          <ActionLinks label="Example table actions">
            <Button variant="link">Create new</Button>
            <Button variant="link">Manage</Button>
          </ActionLinks>
        </SettingGroup>

        <Collapsible
          title="How it works"
          variant="card"
          defaultOpen
          description="Each camera inherits the global settings until one is set for it."
        >
          <CheckboxTree
            label="Example permissions"
            checked={checked}
            onChange={setChecked}
            items={[
              { id: 'live', label: 'Live view', children: [{ id: 'audio', label: 'Live audio' }] },
              {
                id: 'playback',
                label: 'Playback',
                children: [
                  { id: 'download', label: 'Download clips' },
                  { id: 'delete', label: 'Delete footage' },
                ],
              },
            ]}
          />
        </Collapsible>

        <div>
          <Button
            onClick={() => {
              setPanelOpen(true);
            }}
          >
            Open side panel
          </Button>
        </div>

        {/* Task 43: the filter column of a list, and a panel overview's readings and soft link. */}
        <div style={{ display: 'flex', gap: 'var(--space-4)', alignItems: 'flex-start' }}>
          <FilterColumn
            label="Example filters"
            open={filtersOpen}
            onOpenChange={setFiltersOpen}
            activeCount={statuses.length}
            top={
              <>
                <SearchField label="Search the example" />
                <SegmentedControl
                  label="Example view"
                  options={[
                    { value: 'list', label: <Icon icon={List} />, ariaLabel: 'List' },
                    { value: 'grid', label: <Icon icon={LayoutGrid} />, ariaLabel: 'Grid' },
                  ]}
                  value={view}
                  onChange={setView}
                />
              </>
            }
          >
            <FilterGroup
              title="Status"
              options={[
                { value: 'online', label: 'Online', count: 8 },
                { value: 'offline', label: 'Offline', count: 1 },
                { value: 'connecting', label: 'Connecting', count: 1 },
              ].map((option) => ({ ...option, checked: statuses.includes(option.value) }))}
              onToggle={(value) => {
                setStatuses((was) =>
                  was.includes(value) ? was.filter((v) => v !== value) : [...was, value],
                );
              }}
            />
            <FilterGroup title="Tags" options={[]} onToggle={() => undefined} empty="No tags yet" />
          </FilterColumn>
          <div style={{ width: 'var(--size-side-panel)' }}>
            <Readings
              label="Example readings"
              items={[
                { key: 's', text: 'Online', tone: 'success' },
                { key: 'r', icon: Video, text: 'Records always' },
                { key: 'e', icon: Clock, text: 'No events yet' },
              ]}
            />
            <div style={{ marginTop: 'var(--space-4)' }}>
              <SoftLink href={areaHref('gallery')} icon={Film}>
                View recordings
              </SoftLink>
            </div>
          </div>
        </div>
      </div>
      {panelOpen && (
        <SidePanel
          title="Front door"
          onClose={() => {
            setPanelOpen(false);
          }}
          tabs={[
            { value: 'overview', label: 'Overview', icon: Info },
            { value: 'activity', label: 'Activity', icon: Activity },
            { value: 'settings', label: 'Settings', icon: SlidersHorizontal },
          ]}
          tab={panelTab}
          onTabChange={setPanelTab}
        >
          <KeyValueList
            items={[
              { key: 's', label: 'Status', value: <StatusText tone="success">Online</StatusText> },
              { key: 'm', label: 'Model', value: 'Dome 2K' },
              { key: 'a', label: 'Address', value: '192.0.2.10' },
              { key: 'u', label: 'Uptime', value: '7 days' },
            ]}
          />
          <Collapsible title="Advanced">
            <p>Collapsible sections inside the panel.</p>
          </Collapsible>
        </SidePanel>
      )}
    </div>
  );
}
