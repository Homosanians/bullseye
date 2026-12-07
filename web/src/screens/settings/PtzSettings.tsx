import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import { writeCachedCaps } from '../ptz/capsCache';
import type { PtzCapabilities } from '../../api/types';
import { Button } from '../../components/Button';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { PtzCapabilityList, PtzSelfTestDialog } from '../ptz/PtzSelfTest';
import ptzStyles from '../ptz/ptz.module.css';
import { navigate } from '../../navigation';
import { calibrateHref } from '../liveAddress';
import {
  PtzAxisAdvanced,
  PtzControlRows,
  idleTimeSet,
  RETURN_HOME_OWN_INFO,
  ReturnHomeSetting,
} from './sections';
import { OnOffSetting } from './fields';
import { Callout } from '../../components/Callout';
import { AutotrackGroup } from './AutotrackSettings';
import { formatDateTime } from '../../time/boxTime';
import type { SettingsScope } from './useSettingsScope';

/** When the self-test last ran, in the person's own clock. */
const testedText = (caps: PtzCapabilities) =>
  caps.tested && caps.testedAt !== null
    ? `Tested ${formatDateTime(caps.testedAt)}.`
    : 'Not tested yet.';

/** The (i) of the calibration row. */
export const CALIBRATE_INFO =
  'Measures how much of the pan and tilt range the picture spans, in the camera’s Live picture: the camera turns a little, and you click where the middle of the picture went, once for left and right and once for up and down. The Absolute move mode uses the result, and so does Auto once both are measured. Calibrate at the tilt you usually watch at.';

/** How click to move turns the camera, in words: its steps, short timed turns and why, or nothing and why. */
function stepsWords(
  caps: PtzCapabilities,
  t: ReturnType<typeof useTranslation<'core'>>['t'],
): string | null {
  const steps = caps.steps;
  if (!steps) return null;
  if (steps.route === 'none') {
    return steps.pulses === 'ignored' ? t('ptzSteps.none') : t('ptzSteps.noMoves');
  }
  if (steps.route === 'steps') return t('ptzSteps.steps');
  if (steps.learnedFrom !== null) return t('ptzSteps.learned', { camera: steps.learnedFrom });
  return steps.steps === 'ignored' ? t('ptzSteps.pulses') : t('ptzSteps.pulsesNoSteps');
}

/**
 * Click to move's row: how a click and autotrack turn the camera, as the box saw it, and "Try steps again" wherever
 * what it saw (or another camera of the model saw) took the camera's steps away. The button carries the wait; the row's words change
 * with the answer.
 */
export function ClickToMoveRow({
  deviceId,
  caps,
  onCaps,
}: {
  deviceId: string;
  caps: PtzCapabilities;
  onCaps: (caps: PtzCapabilities) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [busy, setBusy] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);
  const words = stepsWords(caps, t);
  const steps = caps.steps;
  if (!steps || words === null) return null;
  const seen =
    steps.at !== null && steps.seenBy !== null && steps.learnedFrom === null
      ? t('ptzSteps.seen', { by: steps.seenBy, date: formatDateTime(steps.at) })
      : null;
  const clearable =
    steps.steps === 'ignored' || steps.pulses === 'ignored' || steps.learnedFrom !== null;
  const tryAgain = () => {
    setRefusal(null);
    setBusy(true);
    api.resetPtzSteps(deviceId).then(
      (next) => {
        setBusy(false);
        // Live reads the camera's capabilities from this tab's cache first: what it offers changes with this answer, not at the next reload.
        writeCachedCaps(deviceId, next);
        onCaps(next);
      },
      (error: unknown) => {
        setBusy(false);
        setRefusal(
          error instanceof ApiError
            ? (error.problem.detail ?? error.problem.title)
            : t('autotrackSettings.unreachable'),
        );
      },
    );
  };
  if (!clearable) {
    return (
      <SettingRow label={t('ptzSteps.row')} info={t('ptzSteps.rowInfo')} labelFor="group">
        <span className={ptzStyles.ptzHint}>{words}</span>
      </SettingRow>
    );
  }
  return (
    <SettingRow
      label={t('ptzSteps.row')}
      info={t('ptzSteps.rowInfo')}
      labelFor="group"
      note={refusal ?? [words, seen].filter((part) => part !== null).join(' ')}
    >
      <Button waiting={busy} onClick={tryAgain}>
        {t('ptzSteps.tryAgain')}
      </Button>
    </SettingRow>
  );
}

/**
 * The PTZ section of a camera's Settings: its PTZ controls switch (`ptz.enabled`), what the camera does (the capability record, as the box
 * tested it), the self-test, and the camera's own return-home time; then its Autotrack group. Switched off, the camera counts as
 * fixed: the switch and one line stand for the PTZ and Autotrack cards. A camera that reports no PTZ, or a user who may not control it,
 * sees nothing here.
 */
export function PtzSettings({ deviceId, scope }: { deviceId: string; scope: SettingsScope }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [caps, setCaps] = useState<PtzCapabilities | null>(null);
  const [testing, setTesting] = useState(false);
  // The saved switch, not the draft: the cards go when the save bar has saved it off, and the box is asked again then.
  const enabled = scope.stored('ptz.enabled')?.value !== false;

  // The switch the capabilities were last read under: a read after a saved change is told to Live too.
  const readUnder = useRef<boolean | null>(null);
  const read = useCallback(() => {
    const changed = readUnder.current !== null && readUnder.current !== enabled;
    readUnder.current = enabled;
    api.getPtzCapabilities(deviceId).then(
      (next) => {
        // Live reads the camera's capabilities from this tab's cache first: a switch saved here shows there at once.
        if (changed) writeCachedCaps(deviceId, next);
        setCaps(next);
      },
      () => {
        setCaps(null);
      },
    );
  }, [api, deviceId, enabled]);
  useEffect(() => {
    read();
  }, [read]);

  if (caps === null || (!caps.hasPtz && caps.switchedOff !== true)) return null;
  const toggle = (
    <OnOffSetting
      scope={scope}
      layer="camera"
      path="ptz.enabled"
      label={t('ptzSwitch.label')}
      info={t('ptzSwitch.info')}
    />
  );
  if (!enabled || !caps.hasPtz) {
    return (
      <SettingGroup title={t('ptzSwitch.row')}>
        {toggle}
        <SettingNote>{t('ptzSwitch.off')}</SettingNote>
      </SettingGroup>
    );
  }
  return (
    <>
      <SettingGroup title="PTZ">
        {toggle}
        <div className={ptzStyles.ptzRecord}>
          <p className={ptzStyles.ptzHint}>{testedText(caps)}</p>
          <PtzCapabilityList caps={caps} />
          {caps.offer.selfTest && (
            <Button
              onClick={() => {
                setTesting(true);
              }}
            >
              Run PTZ self-test…
            </Button>
          )}
        </div>
        <ClickToMoveRow deviceId={deviceId} caps={caps} onCaps={setCaps} />
        {caps.noWayHome === true ? (
          // No home in Bullseye (2026-12-06): the camera goes home by itself, as set up in its own app.
          // The idle time stays: after it, Bullseye counts the camera home and its zones resume.
          <>
            <SettingNote>{t('ptzHome.noWayHome')}</SettingNote>
            <ReturnHomeSetting scope={scope} layer="camera" info={RETURN_HOME_OWN_INFO} />
            {/* At 0 (the default) nothing counts it home: one minor warning, on this card only. */}
            {!idleTimeSet(scope) && <Callout tone="warning">{t('ptzHome.noIdleTime')}</Callout>}
          </>
        ) : (
          <ReturnHomeSetting scope={scope} layer="camera" />
        )}
        <PtzControlRows
          scope={scope}
          layer="camera"
          moveModes={caps.moveModes}
          calibrate={
            // A row like the others: its words behind the (i), the button as its control.
            <SettingRow label="Calibration" info={CALIBRATE_INFO} labelFor="group">
              <Button
                onClick={() => {
                  navigate(calibrateHref(deviceId));
                }}
              >
                Calibrate click to move…
              </Button>
            </SettingRow>
          }
        />
        <PtzAxisAdvanced scope={scope} layer="camera" />
        {testing && (
          <PtzSelfTestDialog
            deviceId={deviceId}
            onClose={() => {
              setTesting(false);
            }}
            onDone={(result) => {
              setCaps(result.capabilities);
            }}
          />
        )}
      </SettingGroup>
      <AutotrackGroup
        deviceId={deviceId}
        scope={scope}
        caps={caps}
        onResponse={(response) => {
          setCaps({ ...caps, response });
        }}
      />
    </>
  );
}
