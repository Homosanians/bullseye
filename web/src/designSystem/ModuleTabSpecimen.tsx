import { Camera } from 'lucide-react';
import { useState } from 'react';
import { ActionLinks } from '../components/ActionLinks';
import { FactList, FactRow } from '../components/FactRow';
import { Button } from '../components/Button';
import { NumberField } from '../components/NumberField';
import { SettingGroup, SettingNote, SettingRow, SettingSubheading } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { Table, type TableColumn } from '../components/Table';
import settingsStyles from '../screens/settings/settings.module.css';
import { formatPercent } from '../screens/format';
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
            <SettingNote>
              Its work on recorded footage runs in the background with Smart search, after live
              work.
            </SettingNote>
            <ActionLinks label="Background analysis of Licence plates">
              <a href="#modules">Background analysis</a>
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
          <SettingGroup title="Models">
            <SettingRow label="Plate reader version">
              <NumberField
                label="Plate reader version"
                hideLabel
                value="2"
                onChange={() => undefined}
              />
            </SettingRow>
          </SettingGroup>
        ),
        why: "a copy of the model list on a module's tab: two places to change one setting, and each module's tab says a different thing of what they share.",
      }}
    />
  );
}

interface Differing {
  camera: string;
  differs: string;
}

const DIFFERING: readonly Differing[] = [
  { camera: 'Gate', differs: 'Minimum confidence, Plate formats' },
  { camera: 'Dune', differs: 'Minimum plate height' },
];

const DIFFERING_COLUMNS: readonly TableColumn<Differing>[] = [
  {
    key: 'camera',
    header: 'Camera',
    width: 120,
    render: (row) => <a href="#modules">{row.camera}</a>,
  },
  {
    key: 'differs',
    header: 'Differs in',
    wrap: true,
    render: (row) => <span title={row.differs}>{row.differs}</span>,
  },
];

/** The cameras with values of their own: a Table whose camera leads to its block; never a FactList. */
export function CamerasThatDifferSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title="Cameras that differ">
            <Table
              label="Cameras that differ"
              columns={DIFFERING_COLUMNS}
              rows={DIFFERING}
              rowKey={(row) => row.camera}
            />
          </SettingGroup>
        ),
        why: "a Table of links: each camera holding a value of its own, its name leading to its block in the camera's panel, what it differs in wrapping. It follows the page's unsaved camera drafts; none differs, no card.",
      }}
      bad={{
        example: (
          <SettingGroup title="Cameras that differ">
            <FactList label="Cameras that differ">
              {DIFFERING.map((row) => (
                <FactRow
                  key={row.camera}
                  icon={Camera}
                  tone="neutral"
                  mark={row.camera}
                  label={row.camera}
                  value={row.differs}
                />
              ))}
            </FactList>
          </SettingGroup>
        ),
        why: 'a FactList: its rows only say, so nothing leads to the camera where the value is changed.',
      }}
    />
  );
}

/** A camera's block edits that camera's values, and links to the tab where every camera's are. */
export function CameraBlockSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title="Detection">
            <SettingSubheading block="plate-reading">Licence plates</SettingSubheading>
            <MinimumConfidence />
            <ActionLinks
              label="Licence plates for all cameras"
              className={settingsStyles.blockLinks}
            >
              <a href="#modules">All cameras</a>
            </ActionLinks>
          </SettingGroup>
        ),
        why: "the camera's own values, inherited ones marked as the captions rule says, then one link, with no arrow, to the module's tab.",
      }}
      bad={{
        example: (
          <SettingGroup title="Detection">
            <SettingSubheading>Licence plates</SettingSubheading>
            <MinimumConfidence />
            <SettingNote>Changes here apply to every camera.</SettingNote>
          </SettingGroup>
        ),
        why: "a global value edited from a camera's panel: one camera's block changing what every camera uses.",
      }}
    />
  );
}

/**
 * A score as people read it: a whole percent with no space through
 * `formatPercent`, and a state of the setting as its row's note, never in a match's words.
 */
export function ScorePercentSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <>
            <SettingGroup title="Settings">
              <SettingRow label="Match threshold" note="Not calibrated yet">
                <NumberField
                  label="Match threshold"
                  hideLabel
                  value="28"
                  onChange={() => {}}
                  unit="%"
                />
              </SettingRow>
            </SettingGroup>
            <p>{`Gate, 14:02, face ${formatPercent(0.8213)}, likely.`}</p>
            <p>{`QX7KZ93 on Banned. Drive, 14:05, ${formatPercent(0.996)} sure.`}</p>
          </>
        ),
        why: "every score, confidence and sensitivity a whole percent with no space, rounded down (formatPercent; the server says the same). That the threshold is not calibrated is its row's note on the module tab only.",
      }}
      bad={{
        example: (
          <>
            <p>Gate, 14:02, face 0.82, likely, not calibrated yet.</p>
            <p>QX7KZ93 on Banned. Drive, 14:05, 100 % sure.</p>
          </>
        ),
        why: "a raw 0 to 1 number, a space before %, 99.6 rounded up to 100, and a setting's state glued into every match.",
      }}
    />
  );
}
