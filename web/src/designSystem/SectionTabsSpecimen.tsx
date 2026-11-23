import { useState } from 'react';
import { Select } from '../components/Select';
import { Tabs } from '../components/Tabs';
import { DoDont } from './DoDont';

/*
 * Section tabs at phone width (module settings tabs, Task 1) on the design-system page: Settings ›
 * Intelligence's six capsule tabs in a 320 px frame, the track scrolling on its own with the chosen
 * tab in view; beside the counter-example, a Select standing in for the tabs.
 */

const TABS = [
  { value: 'detection', label: 'Detection' },
  { value: 'budget', label: 'Analysis budget' },
  { value: 'models', label: 'Models' },
  { value: 'plates', label: 'Licence plates' },
  { value: 'faces', label: 'Face recognition' },
  { value: 'smart_search', label: 'Smart search' },
];

/** As wide as a phone's content: the bar is wider, so it scrolls in its track. */
const PHONE = { width: 320, maxWidth: '100%' } as const;

export function SectionTabsSpecimen() {
  const [tab, setTab] = useState('plates');
  const [chosen, setChosen] = useState('plates');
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
