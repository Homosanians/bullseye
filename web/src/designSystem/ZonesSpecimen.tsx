import { CompactRows, SettingRow } from '../components/SettingRow';
import { SegmentedControl } from '../components/SegmentedControl';
import { DETECTOR_LABEL_CHOICES } from '../screens/settings/DetectionSettings';
import { Checklist } from '../screens/settings/fields';
import { ZoneForm } from '../screens/zones/ZoneForm';
import type { EditZone } from '../screens/zones/zoneDraft';
import { DoDont } from './DoDont';

/*
 * A zone's form on the design-system page (zones are places, masks hide): the real
 * form for a saved zone that a filter uses, beside the counter-example, a zone that carries its
 * own labels and hours, as the alert zone of 1d did.
 */

const ZONE: EditZone = {
  key: 'gate',
  id: 'zone-gate',
  name: 'Gate',
  kind: 'zone',
  points: [
    { x: 0.1, y: 0.3 },
    { x: 0.6, y: 0.3 },
    { x: 0.6, y: 0.9 },
  ],
  labels: [],
  minBoxHeight: null,
  color: 'series-1',
  usedBy: [{ id: 'rule-gate', name: 'Gate people' }],
};

const KINDS = [
  { value: 'zone', label: 'Zone' },
  { value: 'object_mask', label: 'Object mask' },
  { value: 'motion_mask', label: 'Motion mask' },
] as const;

const HOURS = [
  { value: 'always', label: 'Always' },
  { value: 'custom', label: 'Custom' },
] as const;

export function ZonesSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <CompactRows value>
            <ZoneForm
              zone={ZONE}
              cameraId="gate"
              errors={{}}
              onSet={() => undefined}
              cameraMinBoxHeight={null}
            />
          </CompactRows>
        ),
        why: 'A zone is a place: its kind says what it does, Used by lists the filters that pick it, and Make a filter for this zone opens a new filter with the camera and zone chosen.',
      }}
      bad={{
        example: (
          <CompactRows value>
            <SettingRow kind="choice" summary="Zone" label="Kind" labelFor="group">
              <SegmentedControl
                label="Kind"
                options={KINDS}
                value="zone"
                onChange={() => undefined}
              />
            </SettingRow>
            <SettingRow
              kind="choice"
              summary={DETECTOR_LABEL_CHOICES.filter((c) => c.value === 'person')
                .map((c) => c.label)
                .join(', ')}
              label="Look for"
              labelFor="group"
            >
              {(ids) => (
                <Checklist
                  labelledBy={ids.labelId}
                  choices={DETECTOR_LABEL_CHOICES}
                  ticked={new Set(['person'])}
                  onTick={() => undefined}
                />
              )}
            </SettingRow>
            <SettingRow label="Schedule" labelFor="group">
              <SegmentedControl
                label="Schedule"
                options={HOURS}
                value="always"
                onChange={() => undefined}
              />
            </SettingRow>
          </CompactRows>
        ),
        why: 'Labels and hours on a zone that notifies by itself: a second, hidden filter, which no list of filters shows and no subscription controls.',
      }}
    />
  );
}
