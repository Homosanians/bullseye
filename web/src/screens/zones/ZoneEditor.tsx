import { Plus } from 'lucide-react';
import { useEffect, useId, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { Device } from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Button, useConfirmation } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Icon } from '../../components/Icon';
import { CompactRows, SettingGroup, SettingRow } from '../../components/SettingRow';
import { Skeleton } from '../../components/Skeleton';
import { Slider } from '../../components/Slider';
import { useStill } from '../../search/useStill';
import { caption, current, NumberSetting, OnOffSetting } from '../settings/fields';
import { ScopeLoading, SectionForm } from '../settings/SectionForm';
import settingsStyles from '../settings/settings.module.css';
import type { SettingsScope } from '../settings/useSettingsScope';
import { PolygonCanvas } from './PolygonCanvas';
import { removeCorner } from './polygon';
import type { ZoneDraft } from './zoneDraft';
import { ZoneForm } from './ZoneForm';
import styles from './zones.module.css';

/** The snapshot's width: the zones are drawn on the 640 px picture. */
const SNAPSHOT_WIDTH = 640;

const WAKE_PATH = 'detection.motion_sensitivity';
const MIN_BOX_PATH = 'detection.min_box_height';
const PTZ_AWAY_PATH = 'detection.ptz_away_alerts';

const WAKE_LABEL = 'Wake sensitivity';
const WAKE_INFO =
  'How little movement wakes the detector on this camera. Low: only large movement wakes it. High: small movement wakes it too, and it runs more often.';
const MIN_BOX_LABEL = 'Smallest object';
const MIN_BOX_INFO =
  "Objects shorter than this share of the picture's height are ignored, in every zone that does not set its own. The usual reason to raise it: insects flying at the camera's infrared lights at night.";
const PTZ_AWAY_LABEL = 'Alert on the whole picture while away from home';

/** The camera's own values that the zones work with: they are saved with the panel's settings. */
function CameraValues({ scope, ptz }: { scope: SettingsScope; ptz: boolean }) {
  const stored = scope.stored(WAKE_PATH);
  const wake = current(scope, WAKE_PATH);
  return (
    <SettingGroup title="This camera">
      {stored && (
        <SettingRow
          label={WAKE_LABEL}
          info={WAKE_INFO}
          path={WAKE_PATH}
          error={scope.errors[WAKE_PATH]}
          wide
          {...caption(scope, 'camera', WAKE_PATH, WAKE_LABEL)}
        >
          {(ids) => (
            <div className={styles.wakeSensitivity}>
              <Slider
                id={ids.controlId}
                label={WAKE_LABEL}
                layout="inline"
                min={1}
                max={100}
                value={typeof wake === 'number' ? wake : 1}
                aria-labelledby={ids.labelId}
                aria-describedby={ids.describedBy}
                aria-invalid={ids.invalid ? true : undefined}
                onChange={(value) => {
                  scope.setDraft(WAKE_PATH, { text: String(value), wire: value, complete: true });
                }}
              />
              <div className={styles.wakeEnds} aria-hidden="true">
                <span>Low</span>
                <span>High</span>
              </div>
            </div>
          )}
        </SettingRow>
      )}
      <NumberSetting
        scope={scope}
        layer="camera"
        path={MIN_BOX_PATH}
        label={MIN_BOX_LABEL}
        info={MIN_BOX_INFO}
        unit="%"
        min={0}
        max={30}
        step="any"
      />
      {ptz && (
        <OnOffSetting scope={scope} layer="camera" path={PTZ_AWAY_PATH} label={PTZ_AWAY_LABEL} />
      )}
    </SettingGroup>
  );
}

export interface ZoneEditorProps {
  device: Device;
  /** The zones as edited: the panel holds them, so they outlive a change of tab. */
  draft: ZoneDraft;
  /** The camera's settings layer, for the camera's own values. */
  scope: SettingsScope;
}

/**
 * A camera's zones, drawn on its picture, in its side panel: the picture with the zones over it,
 * the chosen zone's fields under it, and the camera's own values the zones work with. The zones
 * have their own Save and Cancel (Save sends the whole list); the camera's values are settings,
 * saved by the panel's save bar.
 */
export function ZoneEditor({ device, draft, scope }: ZoneEditorProps) {
  const api = useApi();
  const { load } = draft;
  useEffect(() => {
    load();
  }, [load]);

  const [ptz, setPtz] = useState(false);
  useEffect(() => {
    let live = true;
    api.getPtzCapabilities(device.id).then(
      (caps) => {
        if (live) setPtz(caps.hasPtz);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, device.id]);

  // Refresh asks again: the loader keeps a picture by its address.
  const [fresh, setFresh] = useState(0);
  const base = api.snapshotUrl(device.id, SNAPSHOT_WIDTH);
  const url = fresh === 0 ? base : `${base}${base.includes('?') ? '&' : '?'}fresh=${String(fresh)}`;
  const slot = useRef<HTMLDivElement>(null);
  const still = useStill(url, slot);

  const [corner, setCorner] = useState<number | null>(null);
  const saved = useConfirmation();
  const pointsId = useId();
  const failureId = useId();

  const zone = draft.zones.find((one) => one.key === draft.selected) ?? null;
  const pointsError = zone ? draft.errors[`${zone.key}.points`] : undefined;
  const listError = draft.errors.zones;
  const detecting = scope.settings !== null && current(scope, 'detection.enabled') === true;
  const noAlertZone = draft.status === 'ready' && !draft.saved.some((one) => one.kind === 'alert');
  const minBox = current(scope, MIN_BOX_PATH);

  const select = (key: string) => {
    draft.select(key);
    setCorner(null);
  };

  return (
    <CompactRows value>
      <div className={settingsStyles.stack}>
        {ptz && (
          <Callout>
            {/* The picture is the newest recorded frame, wherever the camera points: nothing moves it home first. */}
            Zones belong to the home view: refresh the picture while the camera is at home before
            drawing. Away from home, zone alerts pause; detection continues.
          </Callout>
        )}
        {detecting && noAlertZone && (
          <Callout>
            No alert zone yet: the whole picture alerts. Draw one to alert only there.
          </Callout>
        )}
        <div className={settingsStyles.panelForm}>
          <SettingGroup
            title="Zones"
            action={
              <Button
                variant="link"
                aria-label="Refresh the picture"
                onClick={() => {
                  setFresh((was) => was + 1);
                }}
              >
                Refresh
              </Button>
            }
            footer={
              draft.status === 'ready' ? (
                <>
                  <Button
                    variant="primary"
                    disabled={!draft.changed || draft.pending}
                    confirmed={saved.confirmed}
                    aria-describedby={draft.saveFailure || listError ? failureId : undefined}
                    onClick={() => {
                      void draft.save().then((kept) => {
                        if (kept) saved.confirm('Saved');
                      });
                    }}
                  >
                    Save
                  </Button>
                  <Button
                    variant="text"
                    disabled={!draft.changed || draft.pending}
                    onClick={() => {
                      draft.cancel();
                      setCorner(null);
                    }}
                  >
                    Cancel
                  </Button>
                </>
              ) : undefined
            }
          >
            <div ref={slot} className={styles.zoneEditor}>
              {draft.status === 'failed' ? (
                <Callout tone="danger">
                  {draft.failure?.title ?? 'The zones could not be read'}
                </Callout>
              ) : draft.status !== 'ready' ? (
                <Skeleton className={styles.zonePictureSkeleton} />
              ) : (
                <>
                  <PolygonCanvas
                    zones={draft.zones}
                    selected={draft.selected}
                    corner={corner}
                    onSelect={select}
                    onCorner={setCorner}
                    onPoints={(key, points) => {
                      draft.set(key, 'points', [...points]);
                    }}
                    picture={still?.kind === 'picture' ? still.url : null}
                    alt={`The picture of ${device.name}`}
                    empty={still === null ? 'Loading the picture…' : 'No picture yet'}
                    invalid={pointsError !== undefined}
                    describedBy={pointsError ? pointsId : undefined}
                  />
                  {pointsError && (
                    <p id={pointsId} className={styles.zoneError}>
                      {pointsError}
                    </p>
                  )}
                  <div className={styles.zoneChooser}>
                    {draft.zones.length > 0 && (
                      <div role="group" aria-label="Choose a zone" className={styles.zoneList}>
                        {draft.zones.map((one) => (
                          <Button
                            key={one.key}
                            variant="secondary"
                            aria-pressed={one.key === draft.selected}
                            className={styles.zoneButton}
                            onClick={() => {
                              select(one.key);
                            }}
                          >
                            {one.name.trim() === '' ? 'Unnamed' : one.name}
                          </Button>
                        ))}
                      </div>
                    )}
                    <Button
                      variant="secondary"
                      disabled={!draft.canAdd}
                      onClick={() => {
                        draft.add();
                        setCorner(null);
                      }}
                    >
                      <Icon icon={Plus} size="sm" />
                      Add zone
                    </Button>
                  </div>
                  {zone && (
                    <ActionLinks label={`Edit ${zone.name.trim() === '' ? 'the zone' : zone.name}`}>
                      <Button
                        variant="link"
                        disabled={
                          corner === null || removeCorner(zone.points, corner) === zone.points
                        }
                        onClick={() => {
                          if (corner === null) return;
                          draft.set(zone.key, 'points', [...removeCorner(zone.points, corner)]);
                          setCorner(null);
                        }}
                      >
                        Remove corner
                      </Button>
                      <Button
                        variant="linkDanger"
                        onClick={() => {
                          draft.remove(zone.key);
                          setCorner(null);
                        }}
                      >
                        Remove zone
                      </Button>
                    </ActionLinks>
                  )}
                  {zone && (
                    <ZoneForm
                      key={`${zone.key}-${String(draft.version)}`}
                      zone={zone}
                      errors={draft.errors}
                      onSet={draft.set}
                      cameraMinBoxHeight={typeof minBox === 'number' ? minBox : null}
                    />
                  )}
                  {(listError || draft.saveFailure) && (
                    <div id={failureId}>
                      <Callout tone="danger">{listError ?? draft.saveFailure?.title}</Callout>
                    </div>
                  )}
                </>
              )}
            </div>
          </SettingGroup>
          {scope.settings === null ? (
            <ScopeLoading scope={scope} />
          ) : (
            <SectionForm scope={scope} name={`${device.name} zone settings`} warnUnreadable={false}>
              <CameraValues scope={scope} ptz={ptz} />
            </SectionForm>
          )}
        </div>
      </div>
    </CompactRows>
  );
}
