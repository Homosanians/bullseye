import { useState } from 'react';
import { Badge } from '../components/Badge';
import { Button } from '../components/Button';
import { InfoTip } from '../components/InfoTip';
import { RadioGroup } from '../components/Radio';
import { Select } from '../components/Select';
import { CompactRows, SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import settingsStyles from '../screens/settings/settings.module.css';
import { DoDont } from './DoDont';

/*
 * The jurisdiction picker and a save beyond its preset on the design-system page (1h Task 14;
 * patterns/settings.md, A jurisdiction preset is a radio list, each marked Unverified, and A save
 * beyond a preset asks in the save bar). Development-only words, as the page's own are.
 */

const PRESETS = [
  { value: 'none', label: 'No preset' },
  { value: 'eu-gdpr', label: 'European Union (GDPR)' },
  { value: 'uk-gdpr', label: 'United Kingdom (UK GDPR)' },
  { value: 'us-il-bipa', label: 'United States, Illinois (BIPA)' },
] as const;

type Preset = (typeof PRESETS)[number]['value'];

const NOTICE =
  'A preset is not legal advice and has not been checked by a qualified person. You are responsible for meeting the law where your cameras are.';

function GoodPicker() {
  const [chosen, setChosen] = useState<Preset>('eu-gdpr');
  return (
    <SettingGroup variant="plain">
      <SettingRow
        label="Jurisdiction preset"
        labelFor="group"
        kind="choice"
        summary={PRESETS.find((preset) => preset.value === chosen)?.label ?? chosen}
        note={
          chosen === 'none' ? undefined : (
            <>
              <span>Keep faces of unknown people for: 14 days to 3 days</span>
              <span>Keep face vectors of unknown people for: 14 days to 3 days</span>
            </>
          )
        }
      >
        {(ids) => (
          <RadioGroup
            label="Jurisdiction preset"
            describedBy={ids.describedBy}
            options={PRESETS.map((preset) =>
              preset.value === 'none'
                ? preset
                : {
                    ...preset,
                    badge: <Badge tone="warning">Unverified</Badge>,
                    after: (
                      <InfoTip about={preset.label} placement="bottom" align="start">
                        What it suggests, each value with its reason.
                      </InfoTip>
                    ),
                  },
            )}
            value={chosen}
            onChange={setChosen}
          />
        )}
      </SettingRow>
      <SettingNote>{NOTICE}</SettingNote>
    </SettingGroup>
  );
}

function BadPicker() {
  const [chosen, setChosen] = useState<string>('eu-gdpr');
  return (
    <SettingGroup variant="plain">
      <SettingRow label="Jurisdiction preset">
        <Select
          label="Jurisdiction preset"
          hideLabel
          options={PRESETS}
          value={chosen}
          onChange={(event) => {
            setChosen(event.target.value);
          }}
        />
      </SettingRow>
    </SettingGroup>
  );
}

export function JurisdictionSpecimen() {
  return (
    <DoDont
      good={{
        // A half-width example, as a side panel: the rows compact, the radios under the label.
        example: (
          <CompactRows value>
            <GoodPicker />
          </CompactRows>
        ),
        why: 'one preset per line, each marked Unverified inside its label and its (i) what it suggests; under it, what Save will change; the notice with them.',
      }}
      bad={{
        example: (
          <CompactRows value>
            <BadPicker />
          </CompactRows>
        ),
        why: 'a Select for four choices that each need a sentence: Unverified cannot stand beside an option, nothing says what Save changes, and the notice is gone.',
      }}
    />
  );
}

function SaveBar({ good }: { good: boolean }) {
  return (
    <div className={settingsStyles.notice}>
      {good ? (
        <>
          <p>
            This keeps more than the jurisdiction preset suggests. Nothing has been saved yet;
            saving anyway is written to the audit log.
          </p>
          <ul className={settingsStyles.noticeList}>
            <li>
              Keep face vectors of unknown people for: Beyond the European Union (GDPR) preset,
              which suggests 3 days.
            </li>
          </ul>
          <div className={settingsStyles.noticeActions}>
            <Button variant="primary">Save beyond the preset</Button>
            <Button>Keep editing</Button>
          </div>
        </>
      ) : (
        <p>Saved. Face vectors are kept for 3 days, as the preset says.</p>
      )}
    </div>
  );
}

export function BeyondPresetSpecimen() {
  return (
    <DoDont
      good={{
        example: <SaveBar good />,
        why: 'nothing saved until confirmed: each value with what the preset suggests, Save beyond the preset (busy on itself) and Keep editing.',
      }}
      bad={{
        example: <SaveBar good={false} />,
        why: 'the value quietly taken back to the preset and a status line saying so: a preset suggests and warns, it never locks.',
      }}
    />
  );
}
