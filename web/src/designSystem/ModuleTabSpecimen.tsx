import { useState } from 'react';
import { ActionLinks } from '../components/ActionLinks';
import { Button } from '../components/Button';
import { NumberField } from '../components/NumberField';
import { SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { DoDont } from './DoDont';

/*
 * A module's tab on Settings › Intelligence (module settings tabs, Task 2) on the design-system page:
 * its one home, the switch that reads On while the module runs on any camera, and the Shared card
 * that links to the core tabs. Beside each, the counter-example the owner hit or banned.
 */

function MinimumConfidence() {
  const [confidence, setConfidence] = useState('90');
  return (
    <SettingRow label="Minimum confidence">
      <NumberField
        label="Minimum confidence"
        hideLabel
        value={confidence}
        onChange={setConfidence}
        unit="%"
      />
    </SettingRow>
  );
}

/** A module's home: its tab draws its settings; the 2026-11-08 split put them on another page. */
export function ModuleHomeSpecimen() {
  const [on, setOn] = useState(true);
  return (
    <DoDont
      good={{
        example: (
          <>
            <SettingGroup>
              <SettingRow label="Licence plates">
                <Switch label="Licence plates" hideLabel checked={on} onChange={setOn} />
              </SettingRow>
            </SettingGroup>
            {on && (
              <SettingGroup title="Settings">
                <MinimumConfidence />
              </SettingGroup>
            )}
          </>
        ),
        why: "the module's tab on Intelligence: its switch first, its own settings under it while it is on, drawn by the slot from its manifest. Off, its settings go and their values are kept.",
      }}
      bad={{
        example: (
          <SettingGroup
            title="Licence plates"
            action={<Button variant="link">Module settings</Button>}
          >
            <MinimumConfidence />
          </SettingGroup>
        ),
        why: 'the 2026-11-08 split: a "Licence plates" card on the Detection tab, its switch in a panel on Settings › Modules, and one setting on two global pages.',
      }}
    />
  );
}

/** The switch reads On while the module runs on any camera, and names them when not all. */
export function ModuleSwitchReachSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup>
            <SettingRow label="Licence plates" note="On for Dune, Pantry, Fence">
              <Switch label="Licence plates" hideLabel checked onChange={() => undefined} />
            </SettingRow>
          </SettingGroup>
        ),
        why: 'On while it runs on any camera, the cameras named when it is not on all of them. Off turns it off on every camera; On, with none picked, on all. The Cameras card picks them.',
      }}
      bad={{
        example: (
          <SettingGroup>
            <SettingRow label="Licence plates">
              <Switch label="Licence plates" hideLabel checked={false} onChange={() => undefined} />
            </SettingRow>
          </SettingGroup>
        ),
        why: 'the global value alone: it read Off while plates ran on three cameras, since ticking some cameras stores the switch off globally and on for each of them.',
      }}
    />
  );
}

/** What a module shares is a sentence and a link to the core tab; never a copy of that tab. */
export function ModuleSharedSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title="Shared">
            <SettingNote>Uses the analysis budget, shared with Smart search.</SettingNote>
            <ActionLinks label="Analysis budget of Licence plates">
              <a href="#modules">Analysis budget</a>
            </ActionLinks>
            <SettingNote>Its models are on the Models tab.</SettingNote>
            <ActionLinks label="Models of Licence plates">
              <a href="#modules">Models</a>
            </ActionLinks>
          </SettingGroup>
        ),
        why: 'what it shares with other modules, a sentence each and a link to the core tab that holds it, with no arrow after the words.',
      }}
      bad={{
        example: (
          <SettingGroup title="Analysis budget">
            <SettingRow label="Hourly budget">
              <NumberField
                label="Hourly budget"
                hideLabel
                value="20"
                onChange={() => undefined}
                unit="min"
              />
            </SettingRow>
          </SettingGroup>
        ),
        why: "a copy of the budget or the model list on a module's tab: two places to change one setting, and each module's tab says a different thing of what they share.",
      }}
    />
  );
}
