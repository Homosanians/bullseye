import { useEffect, useMemo, useRef, useState } from 'react';
import type { BoxTime } from '../../api/types';
import { Button } from '../../components/Button';
import { Modal } from '../../components/Modal';
import { SearchField } from '../../components/SearchField';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import inputStyles from '../../components/TextInput.module.css';
import {
  formatDate,
  formatDateTime,
  useBoxTime,
  zoneOffsetLabel,
  type DateFormat,
} from '../../time/boxTime';
import { caption, ChoiceSetting, choiceText, current } from './fields';
import { SectionForm } from './SectionForm';
import styles from './settings.module.css';
import timeStyles from './time.module.css';
import type { SettingsScope } from './useSettingsScope';

/** The settings the Time page edits. */
export const TIME_PATHS = [
  'time.zone',
  'time.clock_format',
  'time.date_format',
  'clock.sync',
  'clock.ntp_server',
] as const;

export const CLOCK_FORMAT_CHOICES = [
  { value: '24h', label: '24-hour' },
  { value: '12h', label: '12-hour' },
];

export const DATE_FORMAT_CHOICES = [
  { value: 'dmy', label: 'Day, month, year' },
  { value: 'mdy', label: 'Month, day, year' },
  { value: 'ymd', label: 'Year, month, day' },
];

export const CLOCK_SYNC_CHOICES = [
  { value: 'box', label: 'Sync from the server' },
  { value: 'ntp', label: 'Use NTP server' },
  { value: 'off', label: 'Off' },
];

export const CLOCK_SYNC_LINES: Readonly<Record<string, string>> = {
  box: "Sync from the server: the server sets each camera's clock and time zone from its own, once an hour.",
  ntp: 'Use NTP server: each camera is pointed at the NTP server below and keeps its own time.',
  off: 'Off: the server does not touch the cameras. Events from a camera with a wrong clock may sit in the wrong place.',
};

/** Every zone the browser knows, with the current one and UTC even where its list lacks them. */
function allZones(selected: string): string[] {
  const known = (Intl as { supportedValuesOf?: (key: string) => string[] }).supportedValuesOf?.(
    'timeZone',
  );
  return Array.from(new Set(['UTC', selected, ...(known ?? [])].filter((zone) => zone !== '')));
}

const MOST_SHOWN = 60;

/** The searchable list of zone names, in a dialog. */
function ZoneDialog({
  selected,
  onChoose,
  onClose,
}: {
  selected: string;
  onChoose: (zone: string) => void;
  onClose: () => void;
}) {
  const [query, setQuery] = useState('');
  const zones = useMemo(() => allZones(selected), [selected]);
  const needle = query.trim().toLowerCase().replace(/\s+/g, '_');
  const matches = zones.filter((zone) => zone.toLowerCase().includes(needle));
  const shown = matches.slice(0, MOST_SHOWN);

  return (
    <Modal title="Time zone" onClose={onClose}>
      <SearchField
        label="Search time zones"
        placeholder="City or region, such as Berlin"
        autoComplete="off"
        spellCheck={false}
        value={query}
        onChange={(event) => {
          setQuery(event.target.value);
        }}
      />
      <p className={timeStyles.zoneCount} role="status">
        {matches.length === 0
          ? 'No time zone matches.'
          : matches.length > shown.length
            ? `Showing ${shown.length} of ${matches.length}. Type more to narrow them.`
            : `${matches.length} ${matches.length === 1 ? 'time zone' : 'time zones'}`}
      </p>
      <ul className={timeStyles.zoneList} aria-label="Time zones">
        {shown.map((zone) => (
          <li key={zone}>
            <button
              type="button"
              className={timeStyles.zoneOption}
              aria-current={zone === selected ? 'true' : undefined}
              onClick={() => {
                onChoose(zone);
              }}
            >
              <span>{zone.replace(/_/g, ' ')}</span>
              <span className={timeStyles.zoneOffset}>{zoneOffsetLabel(zone)}</span>
            </button>
          </li>
        ))}
      </ul>
    </Modal>
  );
}

function ZoneSetting({ scope }: { scope: SettingsScope }) {
  const path = 'time.zone';
  const stored = scope.stored(path);
  const [open, setOpen] = useState(false);
  const opener = useRef<HTMLButtonElement>(null);
  if (!stored) return null;
  const label = 'Time zone';
  const zone = choiceText(current(scope, path));
  const offset = zoneOffsetLabel(zone);
  return (
    <>
      <SettingRow
        label={label}
        info={stored.description}
        path={path}
        error={scope.errors[path]}
        {...caption(scope, 'global', path, label)}
        labelFor="group"
      >
        {(ids) => (
          <Button
            ref={opener}
            className={timeStyles.zoneButton}
            aria-haspopup="dialog"
            aria-invalid={ids.invalid ? true : undefined}
            aria-describedby={ids.describedBy}
            aria-labelledby={`${ids.labelId} ${ids.controlId}`}
            id={ids.controlId}
            onClick={() => {
              setOpen(true);
            }}
          >
            {zone.replace(/_/g, ' ')}
            {offset !== '' ? ` (${offset} now)` : ''}
          </Button>
        )}
      </SettingRow>
      {open && (
        <ZoneDialog
          selected={zone}
          onChoose={(next) => {
            scope.setDraft(path, { wire: next, complete: true });
            setOpen(false);
            opener.current?.focus();
          }}
          onClose={() => {
            setOpen(false);
            opener.current?.focus();
          }}
        />
      )}
    </>
  );
}

/** How the box's check against its NTP server reads, in words. */
export function ntpStateText(ntp: BoxTime['ntp']): string {
  if (ntp.state === 'no-answer') return 'The server did not answer';
  if (ntp.state === 'unchecked' || ntp.offsetMs === null) return 'Not checked yet';
  const off = Math.abs(ntp.offsetMs);
  if (off >= 1000) return `Off by ${(off / 1000).toFixed(1)} s`;
  return off < 5 ? 'In sync' : `Off by ${Math.round(off)} ms`;
}

function NtpStatus() {
  const { time, refresh } = useBoxTime();
  useEffect(() => {
    refresh();
    // Asked once when the page opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  const ntp = time?.ntp;
  return (
    <section aria-label="NTP status" data-testid="ntp-status">
      <dl className={timeStyles.facts}>
        <div className={timeStyles.fact}>
          <dt>NTP server</dt>
          <dd>{ntp ? ntp.server || 'Public pool' : 'Not known yet'}</dd>
        </div>
        <div className={timeStyles.fact}>
          <dt>State</dt>
          <dd>{ntp ? ntpStateText(ntp) : 'Not known yet'}</dd>
        </div>
        <div className={timeStyles.fact}>
          <dt>Last answered</dt>
          <dd>{ntp?.answeredAt ? formatDateTime(ntp.answeredAt, { seconds: true }) : 'Never'}</dd>
        </div>
      </dl>
      <SettingNote>The server reads the time but cannot set it; the host does.</SettingNote>
    </section>
  );
}

/** Tells the app's formats about saved time settings at once, rather than at the next refresh. */
function useAppliedWhenSaved(scope: SettingsScope) {
  const { apply } = useBoxTime();
  useEffect(() => {
    if (scope.savedCount === 0) return;
    const zone = choiceText(scope.stored('time.zone')?.value ?? null);
    const clockFormat = choiceText(scope.stored('time.clock_format')?.value ?? null);
    const dateFormat = choiceText(scope.stored('time.date_format')?.value ?? null);
    apply({
      ...(zone !== '' ? { zone } : {}),
      ...(clockFormat === '12h' || clockFormat === '24h' ? { clockFormat } : {}),
      ...(dateFormat === 'dmy' || dateFormat === 'mdy' || dateFormat === 'ymd'
        ? { dateFormat }
        : {}),
    });
    // Only a new save counts.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [scope.savedCount]);
}

/** The time zone, the clock and the date format, and how the box's own clock stands. */
export function TimeBoxCard({ scope }: { scope: SettingsScope }) {
  useAppliedWhenSaved(scope);
  const [opened] = useState(() => Date.now());
  const chosen = choiceText(current(scope, 'time.date_format'));
  const order: DateFormat = chosen === 'mdy' || chosen === 'ymd' ? chosen : 'dmy';
  const example = formatDate(opened, {
    format: {
      zone: choiceText(current(scope, 'time.zone')) || 'UTC',
      clockFormat: '24h',
      dateFormat: order,
    },
  });
  return (
    <SettingGroup title="Server time">
      <ZoneSetting scope={scope} />
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="time.clock_format"
        label="Clock"
        choices={CLOCK_FORMAT_CHOICES}
      />
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="time.date_format"
        label="Date format"
        look="radios"
        choices={DATE_FORMAT_CHOICES}
      >
        <SettingNote>Today is shown as {example}.</SettingNote>
      </ChoiceSetting>
      <NtpStatus />
    </SettingGroup>
  );
}

function NtpServerSetting({ scope }: { scope: SettingsScope }) {
  const path = 'clock.ntp_server';
  const stored = scope.stored(path);
  if (!stored) return null;
  const label = 'NTP server';
  const value = choiceText(current(scope, path));
  return (
    <SettingRow
      label={label}
      info={stored.description}
      path={path}
      error={scope.errors[path]}
      {...caption(scope, 'global', path, label, (saved) =>
        choiceText(saved) === '' ? 'public pool' : choiceText(saved),
      )}
    >
      {(ids) => (
        <div
          className={`${inputStyles.input} ${ids.invalid ? inputStyles.invalid : ''} ${styles.select}`}
        >
          <input
            id={ids.controlId}
            name="ntp-server"
            autoComplete="off"
            spellCheck={false}
            autoCapitalize="off"
            placeholder="pool.ntp.org"
            aria-invalid={ids.invalid ? true : undefined}
            aria-describedby={ids.describedBy}
            value={value}
            onChange={(event) => {
              const text = event.target.value;
              scope.setDraft(path, {
                text,
                wire: text.trim() === '' ? null : text.trim(),
                complete: true,
              });
            }}
          />
        </div>
      )}
    </SettingRow>
  );
}

/** How the box keeps the cameras' clocks right: a global choice that a camera can override. */
export function TimeCamerasCard({ scope }: { scope: SettingsScope }) {
  const mode = choiceText(current(scope, 'clock.sync'));
  return (
    <SettingGroup title="Cameras on time">
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="clock.sync"
        label="Keep cameras on time"
        look="radios"
        choices={CLOCK_SYNC_CHOICES}
      >
        <SettingNote>{CLOCK_SYNC_LINES[mode] ?? CLOCK_SYNC_LINES.box}</SettingNote>
        {mode === 'ntp' && <NtpServerSetting scope={scope} />}
      </ChoiceSetting>
    </SettingGroup>
  );
}

/** Settings › Time. */
export function TimeSection({ scope }: { scope: SettingsScope }) {
  return (
    <SectionForm scope={scope} name="Time">
      <TimeBoxCard scope={scope} />
      <TimeCamerasCard scope={scope} />
    </SectionForm>
  );
}
