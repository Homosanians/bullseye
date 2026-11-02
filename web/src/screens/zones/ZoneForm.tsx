import { useState } from 'react';
import type { DetectorLabel, ZoneKind } from '../../api/types';
import { NumberField } from '../../components/NumberField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingRow } from '../../components/SettingRow';
import { TextInput } from '../../components/TextInput';
import { DETECTOR_LABEL_CHOICES } from '../settings/DetectionSettings';
import { Checklist, parseNumber } from '../settings/fields';
import { ALL_WEEK, WeekScheduleField } from './WeekScheduleField';
import type { EditZone, ZoneDraft, ZoneErrors } from './zoneDraft';

/** The most a zone's smallest object can be, in percent of the picture's height (the server's bound). */
export const ZONE_MIN_BOX_MAX = 30;

const KIND_CHOICES: readonly { value: ZoneKind; label: string }[] = [
  { value: 'alert', label: 'Alert zone' },
  { value: 'exclude', label: 'Exclusion zone' },
  { value: 'motion_mask', label: 'Motion mask' },
];

/** What each kind does, in plain words: one (i) for the choice. */
const KIND_INFO =
  'Alert zone: an object found inside it alerts, for the labels and hours you choose. Exclusion zone: objects found inside it are ignored, so a busy street never alerts. Motion mask: movement inside it never wakes the detector, such as trees in the wind or a clock on the wall.';

const SCHEDULE_CHOICES = [
  { value: 'always', label: 'Always' },
  { value: 'custom', label: 'Custom' },
] as const;

const MIN_BOX_INFO =
  "Objects shorter than this share of the picture's height are ignored in this zone. Empty: the camera's own value.";

export interface ZoneFormProps {
  zone: EditZone;
  errors: ZoneErrors;
  onSet: ZoneDraft['set'];
  /** The camera's own smallest object, which an empty field stands for. */
  cameraMinBoxHeight: number | null;
}

/** The chosen zone's fields: its name, its kind and, for an alert zone, its labels and hours. */
export function ZoneForm({ zone, errors, onSet, cameraMinBoxHeight }: ZoneFormProps) {
  const error = (field: string) => errors[`${zone.key}.${field}`];
  // The text as typed ("0." on the way to "0.5"); the zone keeps the number.
  const [minText, setMinText] = useState(
    zone.minBoxHeight === null ? '' : String(zone.minBoxHeight),
  );
  const alert = zone.kind === 'alert';
  return (
    <>
      <SettingRow label="Name" error={error('name')}>
        {(ids) => (
          <TextInput
            id={ids.controlId}
            label="Name"
            hideLabel
            aria-labelledby={ids.labelId}
            aria-describedby={ids.describedBy}
            invalid={ids.invalid}
            value={zone.name}
            maxLength={40}
            autoComplete="off"
            onChange={(event) => {
              onSet(zone.key, 'name', event.target.value);
            }}
          />
        )}
      </SettingRow>
      <SettingRow label="Kind" labelFor="group" info={KIND_INFO} error={error('kind')}>
        {(ids) => (
          <SegmentedControl
            label="Kind"
            options={KIND_CHOICES}
            value={zone.kind}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(kind) => {
              onSet(zone.key, 'kind', kind);
            }}
          />
        )}
      </SettingRow>
      {alert && (
        <SettingRow label="Look for" labelFor="group" error={error('labels')}>
          {(ids) => (
            <Checklist
              labelledBy={ids.labelId}
              describedBy={ids.describedBy}
              invalid={ids.invalid}
              choices={DETECTOR_LABEL_CHOICES}
              ticked={new Set(zone.labels)}
              onTick={(label, on) => {
                const labels = on
                  ? [...zone.labels, label as DetectorLabel]
                  : zone.labels.filter((one) => one !== label);
                // In the order the detector names them.
                onSet(
                  zone.key,
                  'labels',
                  DETECTOR_LABEL_CHOICES.map((choice) => choice.value as DetectorLabel).filter(
                    (one) => labels.includes(one),
                  ),
                );
              }}
            />
          )}
        </SettingRow>
      )}
      {alert && (
        <SettingRow label="Schedule" labelFor="group" error={error('schedule')}>
          {(ids) => (
            <SegmentedControl
              label="Schedule"
              options={SCHEDULE_CHOICES}
              value={zone.schedule === null ? 'always' : 'custom'}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(choice) => {
                onSet(zone.key, 'schedule', choice === 'always' ? null : [...ALL_WEEK]);
              }}
            />
          )}
        </SettingRow>
      )}
      {alert && zone.schedule !== null && (
        <SettingRow label="Hours" labelFor="group" wide>
          {(ids) => (
            <WeekScheduleField
              value={zone.schedule ?? ALL_WEEK}
              describedBy={ids.describedBy}
              onChange={(schedule) => {
                onSet(zone.key, 'schedule', schedule);
              }}
            />
          )}
        </SettingRow>
      )}
      <SettingRow
        label="Ignore objects smaller than"
        info={MIN_BOX_INFO}
        error={error('minBoxHeight')}
      >
        {(ids) => (
          <NumberField
            id={ids.controlId}
            label="Ignore objects smaller than"
            externalLabel
            unit="%"
            min={0}
            max={ZONE_MIN_BOX_MAX}
            step="any"
            value={minText}
            placeholder={
              cameraMinBoxHeight === null ? 'Camera' : `${String(cameraMinBoxHeight)}, camera`
            }
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(text) => {
              setMinText(text);
              onSet(zone.key, 'minBoxHeight', parseNumber(text));
            }}
          />
        )}
      </SettingRow>
    </>
  );
}
