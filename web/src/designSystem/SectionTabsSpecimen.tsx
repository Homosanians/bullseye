import { useState } from 'react';
import { Select } from '../components/Select';
import { Tabs } from '../components/Tabs';
import { DoDont } from './DoDont';

/*
 * Section tabs at phone width (module settings tabs, Task 1) on the design-system page: Settings ›
 * Intelligence's six capsule tabs in a 320 px frame, the track scrolling on its own with the chosen
 * tab in view; beside the counter-example, a Select standing in for the tabs. The tab values are the
 * specimen's own, not module ids: core code never names a module (ModuleIsolationTests).
 */

const TABS = [
  { value: 'detection', label: 'Detection' },
  { value: 'budget', label: 'Background analysis' },
  { value: 'models', label: 'Models' },
  { value: 'plate-reading', label: 'Licence plates' },
  { value: 'face-recognition', label: 'Face recognition' },
  { value: 'smart-search', label: 'Smart search' },
];

/** As wide as a phone's content: the bar is wider, so it scrolls in its track. */
const PHONE = { width: 320, maxWidth: '100%' } as const;

export function SectionTabsSpecimen() {
  const [tab, setTab] = useState('plate-reading');
  const [chosen, setChosen] = useState('plate-reading');
  return (
    <DoDont
      good={{
        example: (
          <div style={PHONE}>
            <Tabs
              label="Intelligence"
              idBase="ds-section-tabs"
              tabs={TABS}
              value={tab}
              onChange={setTab}
            />
          </div>
        ),
        why: 'the capsule bar scrolls sideways in its own track, every label whole; the chosen tab is scrolled into view on open and on change, and the page never scrolls sideways.',
      }}
      bad={{
        example: (
          <div style={PHONE}>
            <Select
              label="Section"
              hideLabel
              options={TABS}
              value={chosen}
              onChange={(event) => {
                setChosen(event.target.value);
              }}
            />
          </div>
        ),
        why: 'a Select standing in for the tabs at phone width, or labels cut or wrapped to fit: the sections are hidden behind a press, and the bar differs from the one on a wide screen.',
      }}
    />
  );
}
