import { ChevronRight } from 'lucide-react';
import { useState } from 'react';
import { DurationField } from '../components/DurationField';
import { Icon } from '../components/Icon';
import { SegmentedControl } from '../components/SegmentedControl';
import { CompactRows, PhoneRows, SettingGroup, SettingRow } from '../components/SettingRow';
import { Slider } from '../components/Slider';
import { Switch } from '../components/Switch';
import { PanelRow } from '../filters/SettingRows';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * Setting rows by their control's kind: a camera's Recording group as the
 * 560 px panel draws it, then the same rows as a phone draws them, and the mixed rows of before.
 */

const MODES = [
  { value: 'always', label: 'Always' },
  { value: 'events', label: 'On events' },
  { value: 'off', label: 'Off' },
] as const;

const QUALITY = [
  { value: 'main', label: 'Main' },
  { value: 'sub', label: 'Sub' },
] as const;

const noop = () => undefined;

function Recording() {
  const [mode, setMode] = useState<string>('events');
  const [audio, setAudio] = useState(true);
  const [quality, setQuality] = useState<string>('main');
  const [preRoll, setPreRoll] = useState<number | null>(5);
  const [level, setLevel] = useState(40);
  return (
    <SettingGroup title="Recording">
      <SettingRow label="Record audio" labelFor="group">
        <Switch label="Record audio" hideLabel checked={audio} onChange={setAudio} />
      </SettingRow>
      <SettingRow
        label="Recording"
        labelFor="group"
        kind="choice"
        summary={MODES.find((one) => one.value === mode)?.label ?? mode}
      >
        <SegmentedControl label="Recording" options={MODES} value={mode} onChange={setMode} />
      </SettingRow>
      <SettingRow label="Stream" labelFor="group">
        <SegmentedControl label="Stream" options={QUALITY} value={quality} onChange={setQuality} />
      </SettingRow>
      <SettingRow
        label="Before an event"
        labelFor="group"
        kind="choice"
        summary={`${String(preRoll ?? 0)} sec`}
      >
        <DurationField
          label="Before an event"
          hideLabel
          seconds={preRoll}
          min={0}
          max={60}
          onChange={setPreRoll}
        />
      </SettingRow>
      <SettingRow label="Sensitivity" kind="slider" summary={`${String(level)}%`}>
        {(ids) => (
          <Slider
            id={ids.controlId}
            label="Sensitivity"
            layout="inline"
            value={level}
            formatValue={(value) => `${String(value)}%`}
            onChange={setLevel}
          />
        )}
      </SettingRow>
    </SettingGroup>
  );
}

/** A camera's settings rows by kind: one right edge at 560 px, sheet rows and a slider under its label on a phone. */
export function SettingRowKindsSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <div className={styles.rowKinds}>
            <div className={styles.rowKindsPanel}>
              <CompactRows value>
                <PhoneRows value={false}>
                  <Recording />
                </PhoneRows>
              </CompactRows>
            </div>
            <div className={styles.rowKindsPhone}>
              <CompactRows value>
                <PhoneRows value>
                  <Recording />
                </PhoneRows>
              </CompactRows>
            </div>
          </div>
        ),
        why: 'in the 560 px panel every control ends on one right edge, in the one 240 px column; on a phone the switch and the two-way choice stay right, a choice of three and a duration are value rows, the label then the value with no chevron, the whole row one button that opens a sheet, and the slider goes under its label with its value on the label’s line.',
      }}
      bad={{
        example: (
          <div className={styles.rowKindsPanel}>
            <CompactRows value>
              <PhoneRows value={false}>
                <SettingGroup title="Recording">
                  <SettingRow label="Record audio" labelFor="group">
                    <Switch label="Record audio" hideLabel checked onChange={noop} />
                  </SettingRow>
                  <SettingRow label="Recording" labelFor="group" kind="block">
                    <SegmentedControl
                      label="Recording"
                      options={MODES}
                      value="events"
                      onChange={noop}
                    />
                  </SettingRow>
                  <SettingRow label="Stream" labelFor="group">
                    <SegmentedControl
                      label="Stream"
                      options={QUALITY}
                      value="main"
                      onChange={noop}
                    />
                  </SettingRow>
                  <SettingRow label="Sensitivity" kind="block">
                    {(ids) => (
                      <Slider
                        id={ids.controlId}
                        label="Sensitivity"
                        layout="inline"
                        value={40}
                        onChange={noop}
                      />
                    )}
                  </SettingRow>
                </SettingGroup>
              </PhoneRows>
            </CompactRows>
          </div>
        ),
        why: 'mixed rows, as before: one segmented choice beside its label and the next under it because it did not fit, the slider dropped under its label in a wide panel; the eye finds no edge.',
      }}
    />
  );
}

/** A choice row as any other, drawn in a forced state (hover, pressed) by its wrapper. */
function ChoiceStateRow({ label, value }: { label: string; value: string }) {
  return (
    <SettingRow label={label} labelFor="group" kind="choice" summary={value}>
      <span />
    </SettingRow>
  );
}

/** The old row's look, drawn by hand for the Don't: "label … value ›" for a value changed in place. */
function ChevronRowDont({ label, value }: { label: string; value: string }) {
  return (
    <div className={styles.chevronRowDont}>
      <span className={styles.chevronRowDontLabel}>{label}</span>
      <span className={styles.chevronRowDontValue}>
        {value}
        <Icon icon={ChevronRight} size="sm" />
      </span>
    </div>
  );
}

/**
 * A choice row changes its value in place, so it draws no chevron: the whole
 * row is one button that opens the control in a sheet (a popover on a desktop window). A chevron
 * stays only where a row goes somewhere: a settings menu entry that opens its section.
 */
export function ChoiceRowNoChevronSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <div className={styles.rowKindsPhone}>
            <CompactRows value>
              <PhoneRows value>
                <Recording />
                <p className={styles.caption}>Under the pointer, then pressed:</p>
                <div className={styles.choiceRowHover}>
                  <ChoiceStateRow label="Pre-roll" value="5 sec" />
                </div>
                <div className={styles.choiceRowPressed}>
                  <ChoiceStateRow label="Post-roll" value="10 sec" />
                </div>
              </PhoneRows>
            </CompactRows>
            <p className={styles.caption}>A row that opens under itself:</p>
            <PanelRow label="Urgency" value="Normal" expanded={false} onOpen={noop} />
          </div>
        ),
        why: 'the value in the accent colour, alone at the right end: a press anywhere on the row opens the choice; the row lights under the pointer, darkens while pressed and takes the focus ring, and its name says Change. A row that opens under itself ends in the down caret.',
      }}
      bad={{
        example: (
          <div className={styles.rowKindsPhone}>
            <ChevronRowDont label="Recording" value="On events" />
            <ChevronRowDont label="Before an event" value="5 sec" />
          </div>
        ),
        why: '"value ›" on a row that changes its value in place: the chevron says it goes to another page, and nothing is gone to.',
      }}
    />
  );
}
