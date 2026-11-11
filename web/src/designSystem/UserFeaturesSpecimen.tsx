import { useState } from 'react';
import type { FeatureLevel, UserFeature } from '../api/types';
import { Checkbox } from '../components/Checkbox';
import { FeaturesField } from '../screens/settings/FeaturesField';
import users from '../screens/settings/users.module.css';
import { DoDont } from './DoDont';

/*
 * The Features group of a user's panel (permissions layer 1): the real group, one
 * SegmentedControl per feature, against ticks that cannot say look from change.
 */

const FEATURES: readonly UserFeature[] = [
  {
    id: 'cases',
    name: 'Cases',
    view: 'Their own cases: make them, change them, add clips and notes, share them and delete them.',
    manage: "Every case: see, change and delete anyone's.",
    defaults: { viewOnly: 'view', liveOnly: 'none' },
    module: null,
  },
  {
    id: 'ds_lists',
    name: 'Licence plates',
    view: 'See the plates read on their cameras, the lists and the known vehicles.',
    manage: 'Also add, change and remove lists and known vehicles.',
    defaults: { viewOnly: 'view', liveOnly: 'none' },
    module: 'ds_lists',
  },
];

function Levels() {
  const [value, setValue] = useState<Record<string, FeatureLevel>>({
    cases: 'view',
    ds_lists: 'manage',
  });
  return (
    <div className={users.form}>
      <FeaturesField
        features={FEATURES}
        level="viewOnly"
        value={value}
        onChange={(feature, level) => {
          setValue((was) => ({ ...was, [feature]: level }));
        }}
      />
    </div>
  );
}

/** Before levels: a tick per feature, which says on or off and nothing of look or change. */
function Ticks() {
  return (
    <div className={users.form}>
      <div className={users.group}>
        <span className={users.fieldLabel}>Features</span>
        <Checkbox label="Cases" defaultChecked />
        <Checkbox label="Licence plates" defaultChecked />
      </div>
    </div>
  );
}

export function UserFeaturesSpecimen() {
  return (
    <DoDont
      good={{
        example: <Levels />,
        why: 'one SegmentedControl per feature, No access, View or Manage, its name above it and a line under it that says what the chosen level lets them do; an admin gets one line, "Admins manage every feature.", and no choices.',
      }}
      bad={{
        example: <Ticks />,
        why: 'a tick per feature cannot tell looking from changing, so a user who should only read cases is given the power to delete them.',
      }}
    />
  );
}
