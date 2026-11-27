import type { ReactNode } from 'react';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { ModeSettingValues } from '../api/types';
import { SegmentedControl } from '../components/SegmentedControl';
import { SettingGroup, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { ModeAutotrackCard } from '../screens/settings/ModeAutotrackCard';
import { ModeCaption } from '../screens/settings/ModeCaption';
import { DoDont } from './DoDont';

/*
 * Home and Away (modes plan, Task 4) on the design-system page: Settings › Modes' Automatic
 * autotrack card, and the line a mode's value gets on the Autotrack card's own row, drawn from
 * made-up values with no server: Home off, Away on.
 */

const DS_MODE_VALUES: Record<string, ModeSettingValues> = {
  home: { 'autotrack.enabled': false },
  away: { 'autotrack.enabled': true },
};

/** A box whose modes hold Home off and Away on, and keeps a save for the page's life. */
const DS_MODE_VALUES_API = {
  getModeSettings: (mode: string) => Promise.resolve({ mode, values: DS_MODE_VALUES[mode] ?? {} }),
  saveModeSettings: (mode: string, values: ModeSettingValues) => {
    DS_MODE_VALUES[mode] = values;
    return Promise.resolve({ mode, values });
  },
} as unknown as ApiClient;

const noop = () => undefined;

/** Settings › Modes: Automatic autotrack, a row per mode, As usual, Off or On. */
export function ModeAutotrackSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <ApiContext value={DS_MODE_VALUES_API}>
            <ModeAutotrackCard />
          </ApiContext>
        ),
        why: 'a row per mode, As usual, Off or On, saved by the card’s own Save; As usual leaves it to each camera’s Autotrack, and a click on a picture follows in every mode.',
      }}
      bad={{
        example: (
          <SettingGroup title="Automatic autotrack">
            <SettingRow label="Home" labelFor="group">
              <Switch label="Home" hideLabel checked={false} onChange={noop} />
            </SettingRow>
            <SettingRow label="Away" labelFor="group">
              <Switch label="Away" hideLabel checked onChange={noop} />
            </SettingRow>
          </SettingGroup>
        ),
        why: 'a switch per mode: off cannot say “as without a mode”, so a mode always overrides every camera, and there is no way back.',
      }}
    />
  );
}

/** The Autotrack card's own row: its stored value, and the modes' values on a muted line linked to Modes. */
export function ModeCaptionSpecimen() {
  const row = (note?: ReactNode, description?: string) => (
    <SettingGroup title="Autotrack">
      <SettingRow label="Autotrack" labelFor="group" note={note} description={description}>
        <Switch label="Autotrack" hideLabel checked onChange={noop} />
      </SettingRow>
    </SettingGroup>
  );
  return (
    <>
      <DoDont
        stacked
        good={{
          example: (
            <ApiContext value={DS_MODE_VALUES_API}>
              {row(<ModeCaption path="autotrack.enabled" />)}
            </ApiContext>
          ),
          why: 'the stored value on the switch, and “Home: off, Away: on. Set in Modes” under it, a link to where they are edited.',
        }}
        bad={{
          example: (
            <SettingGroup title="Autotrack">
              <SettingRow label="Autotrack" labelFor="group" kind="choice" summary="Away: on">
                <SegmentedControl
                  label="Autotrack by mode"
                  options={[
                    { value: 'home', label: 'Home: off' },
                    { value: 'away', label: 'Away: on' },
                  ]}
                  value="away"
                  onChange={noop}
                />
              </SettingRow>
            </SettingGroup>
          ),
          why: 'a mode’s value edited inline on the Autotrack card: it is edited on Settings › Modes alone, so one place says what each mode does.',
        }}
      />
      <DoDont
        stacked
        good={{
          example: (
            <ApiContext value={DS_MODE_VALUES_API}>
              {row(<ModeCaption path="autotrack.enabled" />)}
            </ApiContext>
          ),
          why: 'a mode’s value is said on the row, since it changes what Bullseye does at a time the page cannot show.',
        }}
        bad={{
          example: row(undefined, 'Follows the global setting: on'),
          why: 'silent inheritance: the row says only that it follows the global setting, and Home’s off bites with nothing on the page to say so.',
        }}
      />
    </>
  );
}
