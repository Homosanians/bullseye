import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { DetectorLabel, ZoneKind } from '../../api/types';
import { Button } from '../../components/Button';
import { NumberField } from '../../components/NumberField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingRow } from '../../components/SettingRow';
import { TextInput } from '../../components/TextInput';
import { navigate } from '../../navigation';
import { filterHref, zoneFilterHref } from '../events/eventsAddress';
import { DETECTOR_LABEL_CHOICES } from '../settings/DetectionSettings';
import { Checklist, parseNumber } from '../settings/fields';
import type { EditZone, ZoneDraft, ZoneErrors } from './zoneDraft';
import styles from './zones.module.css';

/** The most a zone's smallest object can be, in percent of the picture's height (the server's bound). */
export const ZONE_MIN_BOX_MAX = 30;

export interface ZoneFormProps {
  zone: EditZone;
  /** The camera the zone is drawn on: a filter made for the zone takes it. */
  cameraId: string;
  /** The zone list has edits not saved yet: a filter is made only from saved zones, so none is lost on the way. */
  unsaved?: boolean;
  errors: ZoneErrors;
  onSet: ZoneDraft['set'];
  /** The camera's own smallest object, which an empty field stands for. */
  cameraMinBoxHeight: number | null;
}

/**
 * The chosen zone's fields (zones are places, masks hide): its name, its kind and,
 * for an object mask, the types it hides. A zone carries no labels or hours (they
 * live on filters); in their place, the filters that use it ("Used by", the server's answer) and
 * "Make a filter for this zone", which opens a new filter with this camera and zone chosen.
 */
export function ZoneForm({
  zone,
  cameraId,
  unsaved = false,
  errors,
  onSet,
  cameraMinBoxHeight,
}: ZoneFormProps) {
  const { t } = useTranslation('core');
  const error = (field: string) => errors[`${zone.key}.${field}`];
  // The text as typed ("0." on the way to "0.5"); the zone keeps the number.
  const [minText, setMinText] = useState(
    zone.minBoxHeight === null ? '' : String(zone.minBoxHeight),
  );
  const kinds: readonly { value: ZoneKind; label: string }[] = [
    { value: 'zone', label: t('zones.kindZone') },
    { value: 'object_mask', label: t('zones.kindObjectMask') },
    { value: 'motion_mask', label: t('zones.kindMotionMask') },
    { value: 'privacy_mask', label: t('zones.kindPrivacyMask') },
  ];
  return (
    <>
      <SettingRow label={t('zones.name')} error={error('name')}>
        {(ids) => (
          <TextInput
            id={ids.controlId}
            label={t('zones.name')}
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
      <SettingRow
        kind="choice"
        summary={kinds.find((option) => option.value === zone.kind)?.label ?? ''}
        label={t('zones.kind')}
        labelFor="group"
        info={t('zones.kindInfo')}
        error={error('kind')}
      >
        {(ids) => (
          <SegmentedControl
            label={t('zones.kind')}
            options={kinds}
            value={zone.kind}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(kind) => {
              onSet(zone.key, 'kind', kind);
            }}
          />
        )}
      </SettingRow>
      {zone.kind === 'object_mask' && (
        <SettingRow
          kind="choice"
          summary={
            DETECTOR_LABEL_CHOICES.filter((choice) =>
              zone.labels.includes(choice.value as DetectorLabel),
            )
              .map((choice) => choice.label)
              .join(', ') || t('analysisReplay.panel.noLabels')
          }
          label={t('zones.hides')}
          labelFor="group"
          info={t('zones.hidesInfo')}
          error={error('labels')}
        >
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
      {zone.kind === 'zone' && <UsedBy zone={zone} cameraId={cameraId} unsaved={unsaved} />}
      {zone.kind === 'privacy_mask' ? (
        <p className={styles.zonePrivacyNote} data-testid="zone-privacy-note">
          {t('zones.privacyNote')}
        </p>
      ) : (
        <SettingRow
          label={t('zones.minBox')}
          info={t('zones.minBoxInfo')}
          error={error('minBoxHeight')}
        >
          {(ids) => (
            <NumberField
              id={ids.controlId}
              label={t('zones.minBox')}
              externalLabel
              unit="%"
              min={0}
              max={ZONE_MIN_BOX_MAX}
              step="any"
              value={minText}
              placeholder={
                cameraMinBoxHeight === null
                  ? t('zones.minBoxCamera')
                  : t('zones.minBoxCameraValue', { value: String(cameraMinBoxHeight) })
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
      )}
    </>
  );
}

/**
 * "Used by": the filters I may use that refer to the zone, each a link to it on Events, and "Make a
 * filter for this zone". A zone not saved yet has no id for a filter to name, and leaving with other
 * edits unsaved would drop them, so either says to save first instead of offering the link.
 */
function UsedBy({
  zone,
  cameraId,
  unsaved,
}: {
  zone: EditZone;
  cameraId: string;
  unsaved: boolean;
}) {
  const { t } = useTranslation('core');
  const saved = zone.id !== '';
  const users = zone.usedBy ?? [];
  return (
    <SettingRow label={t('zones.usedBy')} labelFor="group" info={t('zones.usedByInfo')}>
      {(ids) => (
        <div
          className={styles.zoneUsedBy}
          role="group"
          aria-labelledby={ids.labelId}
          data-testid="zone-used-by"
        >
          {!saved ? (
            <p className={styles.zoneUsedByNote}>{t('zones.saveFirst')}</p>
          ) : users.length === 0 ? (
            <p className={styles.zoneUsedByNote}>{t('zones.usedByNone')}</p>
          ) : (
            <ul className={styles.zoneUsedByList}>
              {users.map((user) => (
                <li key={user.id}>
                  <a href={filterHref(user.id)}>{user.name}</a>
                </li>
              ))}
            </ul>
          )}
          {saved && unsaved && (
            <p className={styles.zoneUsedByNote}>{t('zones.saveChangesFirst')}</p>
          )}
          {saved && !unsaved && (
            <Button
              variant="link"
              onClick={() => {
                navigate(zoneFilterHref({ cameraId, zoneId: zone.id, name: zone.name }));
              }}
            >
              {t('zones.makeFilter')}
            </Button>
          )}
        </div>
      )}
    </SettingRow>
  );
}
