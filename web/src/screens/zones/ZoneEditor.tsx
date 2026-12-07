import { Maximize2, Plus } from 'lucide-react';
import { useCallback, useContext, useEffect, useId, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { Device, PtzCapabilities } from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Icon } from '../../components/Icon';
import { CompactRows, SettingGroup, SettingRow } from '../../components/SettingRow';
import { Skeleton } from '../../components/Skeleton';
import { Slider } from '../../components/Slider';
import { STILL_TIMEOUT_MS, type StillResult } from '../../search/stills';
import { useStill } from '../../search/useStill';
import { caption, current, NumberSetting, OnOffSetting } from '../settings/fields';
import { ScopeLoading, SectionForm } from '../settings/SectionForm';
import settingsStyles from '../settings/settings.module.css';
import type { SettingsScope } from '../settings/useSettingsScope';
import { PolygonCanvas } from './PolygonCanvas';
import { removeCorner } from './polygon';
import type { ZoneDraft } from './zoneDraft';
import { idleTimeSet } from '../settings/sections';
import { HOME_NONE, HOME_OWN, HOME_OWN_NO_IDLE_TIME, useHomePicture } from './useHomePicture';
import { ZoneForm } from './ZoneForm';
import { ZoneStageContext } from './zoneStage';
import { navigate } from '../../navigation';
import { cameraSettingsHref } from '../liveAddress';
import styles from './zones.module.css';

/** The snapshot's width: the zones are drawn on the 640 px picture. */
const SNAPSHOT_WIDTH = 640;

/** How long the picture is waited for before the box says it did not come: two still timeouts. */
export const ZONE_PICTURE_WAIT_MS = 2 * STILL_TIMEOUT_MS;

/** Over the big picture, while the still recorded at home stands in for the live view. */
export const HOME_VIEW_NOTE = 'Showing the home view while you edit zones';
/** Over the big picture of a PTZ camera before a picture was taken at home in this panel. */
export const LAST_PICTURE_NOTE =
  'Showing the last recorded picture: go home to edit on the home view';
export const FULL_PICTURE = 'Edit on the full picture';

/** The go home button's words. */
export const GO_HOME = 'Go home and take the picture';

/** How long going home and taking the picture can take: "up to 90 s". */
export function homeWaitWords(seconds: number): string {
  return `up to ${String(seconds)} s`;
}

/** The go home button's tooltip: what it does and how long it can take. */
export function homeWaitTip(seconds: number): string {
  return `Moves the camera home and waits for a picture recorded there, ${homeWaitWords(seconds)}`;
}

export const PICTURE_LATE = 'The picture did not come. Refresh to ask again.';

/** The words over the picture box while it has no picture: none while it comes, or why there is none. */
export function pictureWords(still: StillResult | null, late: boolean): string {
  if (still === null) return late ? PICTURE_LATE : '';
  if (still.kind === 'picture') return '';
  switch (still.reason) {
    case 'no-recording':
      return 'Nothing recorded yet, so there is no picture.';
    case 'not-yet':
      return 'No picture recorded yet. Refresh in a minute.';
    case 'busy':
      return 'Bullseye is busy. Refresh in a minute.';
    default:
      return 'The picture could not be read. Refresh to ask again.';
  }
}

const WAKE_PATH = 'detection.motion_sensitivity';
const MIN_BOX_PATH = 'detection.min_box_height';
const PTZ_AWAY_PATH = 'detection.ptz_away_alerts';

const WAKE_LABEL = 'Wake sensitivity';
const WAKE_INFO =
  'How little movement wakes the detector on this camera. Low: only large movement wakes it. High: small movement wakes it too, and it runs more often.';
/** The wake sensitivity as read out: its value and which way is more sensitive. */
export function wakeText(value: number): string {
  return `${String(value)} of 100, higher wakes on smaller movement`;
}
const MIN_BOX_LABEL = 'Smallest object';
const MIN_BOX_INFO =
  "Objects shorter than this share of the picture's height are ignored, in every zone that does not set its own. The usual reason to raise it: insects flying at the camera's infrared lights at night.";
const PTZ_AWAY_LABEL = 'Alert on the whole picture while away from home';

/** The camera's own values that the zones work with: they are saved with the panel's settings. */
function CameraValues({ scope, ptz }: { scope: SettingsScope; ptz: boolean }) {
  const stored = scope.stored(WAKE_PATH);
  const wake = current(scope, WAKE_PATH);
  const wakeValue = typeof wake === 'number' ? wake : 1;
  return (
    <SettingGroup title="This camera">
      {stored && (
        <SettingRow
          kind="slider"
          summary={String(wakeValue)}
          label={WAKE_LABEL}
          info={WAKE_INFO}
          path={WAKE_PATH}
          error={scope.errors[WAKE_PATH]}
          {...caption(scope, 'camera', WAKE_PATH, WAKE_LABEL)}
        >
          {(ids) => (
            // The track and its value only: the (i) says which way is more sensitive,
            // and the value's words say it to a screen reader.
            <Slider
              id={ids.controlId}
              label={WAKE_LABEL}
              layout="inline"
              min={1}
              max={100}
              value={wakeValue}
              aria-valuetext={wakeText(wakeValue)}
              aria-labelledby={ids.labelId}
              aria-describedby={ids.describedBy}
              aria-invalid={ids.invalid ? true : undefined}
              onChange={(value) => {
                scope.setDraft(WAKE_PATH, { text: String(value), wire: value, complete: true });
              }}
            />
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
  /** The box's segment length in seconds: how long a picture taken at home can take. */
  segmentSeconds: number;
}

/**
 * A camera's zones, drawn on its picture, in its side panel: the picture with the zones over it,
 * the chosen zone's fields under it, and the camera's own values the zones work with. The zone
 * list and the camera's values are both saved and discarded by the panel's one save bar.
 */
export function ZoneEditor({ device, draft, scope, segmentSeconds }: ZoneEditorProps) {
  const api = useApi();
  const { t } = useTranslation('core');
  const { load } = draft;
  useEffect(() => {
    load();
  }, [load]);

  const [caps, setCaps] = useState<PtzCapabilities | null>(null);
  useEffect(() => {
    let live = true;
    api.getPtzCapabilities(device.id).then(
      (answer) => {
        if (live) setCaps(answer);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, device.id]);
  const ptz = caps?.hasPtz === true;
  const hasHome = caps?.offer.goHome === true;

  // Refresh asks again: the loader keeps a picture by its address.
  const [fresh, setFresh] = useState(0);
  const refresh = useCallback(() => {
    setFresh((was) => was + 1);
  }, []);
  const base = api.snapshotUrl(device.id, SNAPSHOT_WIDTH);
  const url = fresh === 0 ? base : `${base}${base.includes('?') ? '&' : '?'}fresh=${String(fresh)}`;
  const slot = useRef<HTMLDivElement>(null);
  const still = useStill(url, slot);
  // While a newer picture is asked for, the last one stays: no "Loading" between two pictures.
  const [lastPicture, setLastPicture] = useState<string | null>(null);
  const pictureNow = still?.kind === 'picture' ? still.url : null;
  if (pictureNow !== null && pictureNow !== lastPicture) setLastPicture(pictureNow);
  const picture = pictureNow ?? (still === null ? lastPicture : null);
  const home = useHomePicture({ deviceId: device.id, segmentSeconds, still, refresh });
  // An ask that has not been answered in time says so, with Refresh in the card's head: the box
  // never says "Loading" for good.
  const [lateUrl, setLateUrl] = useState<string | null>(null);
  const waiting = still === null;
  useEffect(() => {
    if (!waiting) return;
    const timer = setTimeout(() => {
      setLateUrl(url);
    }, ZONE_PICTURE_WAIT_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [url, waiting]);
  const late = waiting && lateUrl === url;

  // A chosen corner holds for one version of the list: Discard and Save (in the panel's save
  // bar) put the zones back or anew, and no corner stays chosen.
  const [chosen, setChosen] = useState<{ corner: number; version: number } | null>(null);
  const corner = chosen?.version === draft.version ? chosen.corner : null;
  const setCorner = (next: number | null) => {
    setChosen(next === null ? null : { corner: next, version: draft.version });
  };
  const pointsId = useId();
  const noHomeId = useId();

  const zone = draft.zones.find((one) => one.key === draft.selected) ?? null;
  const pointsError = zone ? draft.errors[`${zone.key}.points`] : undefined;
  const listError = draft.errors.zones;
  const minBox = current(scope, MIN_BOX_PATH);

  const select = (key: string) => {
    draft.select(key);
    setCorner(null);
  };

  // Over the camera view, the canvas is drawn on its big picture and not in the small box: the
  // editor's state stays here, so both hosts are one editor.
  const stage = useContext(ZoneStageContext);
  const setEditing = stage?.setEditing;
  useEffect(() => {
    if (!setEditing) return;
    setEditing(true);
    return () => {
      setEditing(false);
    };
  }, [setEditing]);
  const big = stage?.host ?? null;
  // Zones belong to the home view: a camera with a home position edits on its
  // still, never on a live view the camera may have moved away; one without edits on live.
  const onStill = ptz && hasHome;
  const canvasFor = (overlay: boolean) => (
    <PolygonCanvas
      zones={draft.zones}
      selected={draft.selected}
      corner={corner}
      onSelect={select}
      onCorner={setCorner}
      onPoints={(key, points) => {
        draft.set(key, 'points', [...points]);
      }}
      picture={overlay && !onStill ? null : picture}
      alt={`The picture of ${device.name}`}
      empty={overlay && !onStill ? '' : pictureWords(still, late)}
      invalid={pointsError !== undefined}
      describedBy={pointsError ? pointsId : undefined}
      overlay={overlay}
    />
  );

  return (
    <CompactRows value>
      <div className={settingsStyles.stack}>
        {ptz && (
          <Callout>
            {/* The picture is the newest recorded frame, wherever the camera points: the button moves it home first. */}
            {t('zones.ptzNote')}
          </Callout>
        )}
        <div className={settingsStyles.panelForm}>
          <SettingGroup
            title="Zones"
            action={
              <ActionLinks>
                {ptz && (
                  <Button
                    variant="link"
                    disabled={!hasHome}
                    // aria-disabled while it works: a disabled button would drop the focus.
                    aria-disabled={home.busy || undefined}
                    waiting={home.busy}
                    // Its wait is only its spinner (README rule 24); how long it can take is on
                    // its tooltip and in its name, after its words (the name holds the label).
                    title={homeWaitTip(home.waitSeconds)}
                    aria-label={`${GO_HOME}, ${homeWaitWords(home.waitSeconds)}`}
                    aria-describedby={hasHome ? undefined : noHomeId}
                    onClick={home.go}
                  >
                    {GO_HOME}
                  </Button>
                )}
                <Button variant="link" aria-label="Refresh the picture" onClick={refresh}>
                  Refresh
                </Button>
              </ActionLinks>
            }
          >
            <div ref={slot} className={styles.zoneEditor}>
              {ptz && (
                <div className={styles.zoneHome}>
                  {!hasHome && (
                    <p id={noHomeId}>
                      {caps.noWayHome !== true
                        ? HOME_NONE
                        : idleTimeSet(scope)
                          ? HOME_OWN
                          : HOME_OWN_NO_IDLE_TIME}
                    </p>
                  )}
                  <div role="alert">{home.message && <p>{home.message}</p>}</div>
                </div>
              )}
              {draft.status === 'failed' ? (
                <Callout tone="danger">
                  {draft.failure?.title ?? 'The zones could not be read'}
                </Callout>
              ) : draft.status !== 'ready' ? (
                <Skeleton className={styles.zonePictureSkeleton} />
              ) : (
                <>
                  {big === null ? (
                    <div className={styles.zonePictureFrame}>
                      {canvasFor(false)}
                      {stage === null && (
                        // The panel's picture stays small: the camera view draws the zones on all
                        // of it. An expand mark in the picture's corner, where "bigger" is looked for.
                        <Button
                          variant="text"
                          icon
                          className={styles.zoneExpand}
                          aria-label={FULL_PICTURE}
                          title={FULL_PICTURE}
                          onClick={() => {
                            navigate(cameraSettingsHref(device.id, 'zones'));
                          }}
                        >
                          <Icon icon={Maximize2} size="sm" />
                        </Button>
                      )}
                    </div>
                  ) : (
                    createPortal(
                      <>
                        {canvasFor(true)}
                        {onStill && (
                          <p className={styles.zoneStageNote}>
                            {home.taken ? HOME_VIEW_NOTE : LAST_PICTURE_NOTE}
                          </p>
                        )}
                      </>,
                      big,
                    )
                  )}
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
                      cameraId={device.id}
                      unsaved={draft.changed}
                      errors={draft.errors}
                      onSet={draft.set}
                      cameraMinBoxHeight={typeof minBox === 'number' ? minBox : null}
                    />
                  )}
                  {/* A refusal no field explains: said when it comes, the save bar's Save has no field to point at. */}
                  <div role="alert">
                    {(listError || draft.saveFailure) && (
                      <Callout tone="danger">{listError ?? draft.saveFailure?.title}</Callout>
                    )}
                  </div>
                </>
              )}
            </div>
          </SettingGroup>
          {scope.settings === null ? (
            <ScopeLoading scope={scope} />
          ) : (
            <SectionForm
              scope={scope}
              name={`${device.name} zone settings`}
              warnUnreadable={false}
              savesWithBar
            >
              <CameraValues scope={scope} ptz={ptz} />
            </SectionForm>
          )}
        </div>
      </div>
    </CompactRows>
  );
}
