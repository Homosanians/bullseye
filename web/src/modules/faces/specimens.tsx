import { useState, type ReactNode } from 'react';
import { NumberField } from '../../components/NumberField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { DoDont } from '../../designSystem/DoDont';

/*
 * Face recognition's specimens on the design-system page (design-system/patterns/settings.md › A
 * module's one of a few is a choice), found by file so the core names no module. Development-only
 * words, as the page's own are.
 */

/** A specimen block of the design-system page: its anchor, title, rule and drawing. */
export interface Specimen {
  id: string;
  title: string;
  rule: string;
  draw: () => ReactNode;
}

const TIERS = [
  { value: 'auto', label: 'Automatic' },
  { value: 'on', label: 'On' },
  { value: 'off', label: 'Off' },
] as const;

type Tier = (typeof TIERS)[number]['value'];

function VectorDays() {
  const [days, setDays] = useState('14');
  return (
    <SettingRow label="Keep face vectors of unknown people for">
      <NumberField
        label="Keep face vectors of unknown people for"
        hideLabel
        value={days}
        onChange={setDays}
        unit="days"
      />
    </SettingRow>
  );
}

function ChoiceSpecimen() {
  const [tier, setTier] = useState<Tier>('auto');
  const [picked, setPicked] = useState<string>('auto');
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title="Settings">
            <SettingRow label="Middle tier">
              <SegmentedControl
                label="Middle tier"
                options={TIERS}
                value={tier}
                onChange={setTier}
              />
            </SettingRow>
            <VectorDays />
          </SettingGroup>
        ),
        why: "a module's setting of two to four values is its field spec's `choice`, drawn by the slot as ChoiceSetting's segmented capsule, every value in sight.",
      }}
      bad={{
        example: (
          <SettingGroup title="Settings">
            <SettingRow label="Middle tier">
              <Select
                label="Middle tier"
                hideLabel
                options={TIERS}
                value={picked}
                onChange={(event) => {
                  setPicked(event.target.value);
                }}
              />
            </SettingRow>
            <VectorDays />
          </SettingGroup>
        ),
        why: 'a Select for three short values, or a custom row of the module’s own: the values hide behind a press and the row looks unlike every other choice.',
      }}
    />
  );
}

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'module-choice',
    title: 'Face recognition: a choice of a few',
    rule: "Module settings tabs, Task 5: a module's setting of two to four values is a `choice` field spec, drawn as ChoiceSetting's segmented capsule on its tab and in a camera's block. Middle tier (Automatic, On, Off) will be one once face analysis reads it; it is not drawn before.",
    draw: () => <ChoiceSpecimen />,
  },
];
