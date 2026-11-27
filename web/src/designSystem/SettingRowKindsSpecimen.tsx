import { useState } from 'react';
import { DurationField } from '../components/DurationField';
import { SegmentedControl } from '../components/SegmentedControl';
import { CompactRows, PhoneRows, SettingGroup, SettingRow } from '../components/SettingRow';
import { Slider } from '../components/Slider';
import { Switch } from '../components/Switch';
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
        why: 'in the 560 px panel every control ends on one right edge, in the one 240 px column; on a phone the switch and the two-way choice stay right, a choice of three and a duration are value rows, the label then the value and a chevron, that open a sheet, and the slider goes under its label with its value on the label’s line.',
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
