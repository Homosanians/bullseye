import { Badge } from '../../components/Badge';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import { usePermissions } from '../../api/permissions';
import type {
  CameraFollowRule,
  PtzCapabilities,
  PtzPreset,
  PtzResponse,
  PtzSpeedStep,
} from '../../api/types';
import { useSaveFailures } from '../../components/saveFailure';
import { followRuleRefusalWords } from '../../filters/problems';
import { cameraPeopleHref } from '../events/eventsAddress';
import { ActionLinks } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Collapsible } from '../../components/Collapsible';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Select, type SelectOption } from '../../components/Select';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { DETECTION, useDetectionShown } from '../../modules/detection/detection';
import { moduleHref } from '../../modules/ModuleSettings';
import { navigate } from '../../navigation';
import { formatDateTime } from '../../time/boxTime';
import { calibrateHref } from '../liveAddress';
import { noteFollowRule } from '../ptz/followRules';
import { autotrackModeChoices } from './autotrackModes';
import { useModeCaption } from './ModeCaption';
import {
  caption,
  ChoiceSetting,
  choiceText,
  current,
  DurationSetting,
  NumberSetting,
  OnOffSetting,
  type Layer,
} from './fields';
import type { SettingsScope } from './useSettingsScope';

/*
 * Autotrack's settings (1k Task 9): a PTZ camera follows a person or a vehicle by itself. Globally, the values a camera inherits;
 * on a camera, those and what depends on the camera itself: what it still needs, its measured response, how it moves and where it
 * goes back to, and, on a camera that zooms, whether a follow zooms to keep the target's size (`autotrack.zoom`, 1k Task 12). The words are
 * `autotrackSettings` in the core catalog.
 */

/** Autotrack's settings a camera can take from the global ones. */
export const AUTOTRACK_GLOBAL_PATHS = [
  'autotrack.enabled',
  'autotrack.lost_after',
  'autotrack.max_duration',
  'autotrack.dead_zone',
  'autotrack.cooldown',
  'autotrack.zoom',
  'autotrack.prefer_people',
  'autotrack.aim',
] as const;

/** Autotrack's settings a camera's panel edits: the global ones and its own. */
export const AUTOTRACK_CAMERA_PATHS = [
  ...AUTOTRACK_GLOBAL_PATHS,
  'autotrack.move_mode',
  'autotrack.return_preset',
] as const;

/** The settings under the group's closed Advanced: not for every setup. */
const ADVANCED_PATHS = ['autotrack.dead_zone', 'autotrack.cooldown'];

/** The Advanced of the group: last in it, opened by a refused row in it or a jump to one (as `PtzAxisAdvanced`). */
function AutotrackAdvanced({
  scope,
  layer,
  open,
}: {
  scope: SettingsScope;
  layer: Layer;
  open: boolean;
}) {
  const { t } = useTranslation('core');
  const forced =
    ADVANCED_PATHS.some((path) => scope.errors[path] !== undefined) ||
    (scope.focusRequest !== null && ADVANCED_PATHS.includes(scope.focusRequest));
  return (
    <Collapsible title={t('autotrackSettings.advanced')} defaultOpen={open} forceOpen={forced}>
      <NumberSetting
        scope={scope}
        layer={layer}
        path="autotrack.dead_zone"
        label={t('autotrackSettings.deadZone')}
        info={t('autotrackSettings.deadZoneInfo')}
        unit={t('autotrackSettings.deadZoneUnit')}
        min={0.05}
        max={0.4}
        step={0.01}
      />
      <DurationSetting
        scope={scope}
        layer={layer}
        path="autotrack.cooldown"
        label={t('autotrackSettings.cooldown')}
        info={t('autotrackSettings.cooldownInfo')}
        min={0}
        max={600}
      />
    </Collapsible>
  );
}

/**
 * The switch, globally and on a camera alike. On a camera whose autotrack is experimental (steps, no position read back, no working home; owner,
 * 2026-11-22) it is marked Experimental and its hint says why: such a camera follows only when it is switched on here, never from the global switch.
 */
function AutotrackSwitch({
  scope,
  layer,
  experimental = false,
}: {
  scope: SettingsScope;
  layer: Layer;
  experimental?: boolean;
}) {
  const { t } = useTranslation('core');
  // A mode's value is shown, never edited, here (modes spec 2026-11-23): "Home: off, Away: on. Set in Modes".
  const modes = useModeCaption('autotrack.enabled');
  return (
    <OnOffSetting
      scope={scope}
      layer={layer}
      path="autotrack.enabled"
      label={t('autotrackSettings.enabled')}
      note={modes ?? undefined}
      info={
        experimental
          ? `${t('autotrackSettings.enabledInfo')} ${t('autotrackSettings.experimentalHint')}`
          : t('autotrackSettings.enabledInfo')
      }
      badge={
        experimental ? (
          <Badge tone="warning">{t('autotrackSettings.experimental')}</Badge>
        ) : undefined
      }
      ownOnly={experimental}
    />
  );
}

function AutotrackTimes({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const { t } = useTranslation('core');
  return (
    <>
      <DurationSetting
        scope={scope}
        layer={layer}
        path="autotrack.lost_after"
        label={t('autotrackSettings.lostAfter')}
        info={t('autotrackSettings.lostAfterInfo')}
        min={1}
        max={60}
      />
      <DurationSetting
        scope={scope}
        layer={layer}
        path="autotrack.max_duration"
        label={t('autotrackSettings.maxDuration')}
        info={t('autotrackSettings.maxDurationInfo')}
        min={0}
        max={3600}
      />
    </>
  );
}

/**
 * Zoom to keep the target's size (1k Task 12): a switch, off unless switched on. Globally always; on a camera only where it can zoom (`offer.followZoom`):
 * a switch that does nothing on a camera is never shown.
 */
function AutotrackZoom({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const { t } = useTranslation('core');
  return (
    <OnOffSetting
      scope={scope}
      layer={layer}
      path="autotrack.zoom"
      label={t('autotrackSettings.zoom')}
      info={t('autotrackSettings.zoomInfo')}
    />
  );
}

/**
 * People first: a switch, on unless switched off, globally and on a camera alike. A filter's follow starts on a person before a
 * vehicle, and a follow of a vehicle moves to a person who comes into view.
 */
function AutotrackPreferPeople({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const { t } = useTranslation('core');
  return (
    <OnOffSetting
      scope={scope}
      layer={layer}
      path="autotrack.prefer_people"
      label={t('autotrackSettings.preferPeople')}
      info={t('autotrackSettings.preferPeopleInfo')}
    />
  );
}

/**
 * Which part of the followed target the camera aims at (`autotrack.aim`): stacked radios, globally and on a camera
 * alike, the chosen one's hint as the row's live line.
 */
function AutotrackAim({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const { t } = useTranslation('core');
  const value = choiceText(current(scope, 'autotrack.aim'));
  const hints: Record<string, string> = {
    head_body: t('autotrackSettings.aimHeadBodyHint'),
    centre: t('autotrackSettings.aimCentreHint'),
    edges: t('autotrackSettings.aimEdgesHint'),
  };
  return (
    <ChoiceSetting
      scope={scope}
      layer={layer}
      path="autotrack.aim"
      label={t('autotrackSettings.aim')}
      info={t('autotrackSettings.aimInfo')}
      choices={[
        { value: 'head_body', label: t('autotrackSettings.aimHeadBody') },
        { value: 'centre', label: t('autotrackSettings.aimCentre') },
        { value: 'edges', label: t('autotrackSettings.aimEdges') },
      ]}
      look="radios"
      note={hints[value]}
    />
  );
}

/** Settings › Cameras › Autotrack: what every PTZ camera's follows take unless a camera sets its own. */
export function AutotrackCard({ scope, open = false }: { scope: SettingsScope; open?: boolean }) {
  const { t } = useTranslation('core');
  return (
    <SettingGroup title={t('autotrackSettings.title')} info={t('autotrackSettings.info')}>
      <AutotrackSwitch scope={scope} layer="global" />
      <AutotrackTimes scope={scope} layer="global" />
      <AutotrackAim scope={scope} layer="global" />
      <AutotrackPreferPeople scope={scope} layer="global" />
      <AutotrackZoom scope={scope} layer="global" />
      <AutotrackAdvanced scope={scope} layer="global" open={open} />
    </SettingGroup>
  );
}

/** The measured figures, read-only. */
function ResponseFigures({ response }: { response: PtzResponse }) {
  const { t } = useTranslation('core');
  const notMeasured = t('autotrackSettings.notMeasured');
  /** Seconds from milliseconds, to a tenth ("0.6 s"). */
  const seconds = (ms: number | null) =>
    ms === null
      ? notMeasured
      : t('autotrackSettings.seconds', { seconds: Math.round(ms / 100) / 10 });
  /**
   * An axis's speeds, slowest first, in pictures a second. None while the view is not calibrated: the box measured the camera's own
   * speeds but works out the picture's from the calibration, so that is what is said, not "Not measured".
   */
  const speeds = (steps: readonly PtzSpeedStep[]) => {
    const first = steps[0];
    const last = steps.at(-1);
    const round = (value: number) => Math.round(value * 100) / 100;
    if (!first || !last) {
      return response.missing.calibration !== undefined
        ? t('autotrackSettings.needsCalibration')
        : notMeasured;
    }
    return steps.length === 1
      ? t('autotrackSettings.oneSpeed', { speed: round(first.imageSpeed) })
      : t('autotrackSettings.speeds', {
          slowest: round(first.imageSpeed),
          fastest: round(last.imageSpeed),
          count: steps.length,
        });
  };
  // What the measurement could not find, in the box's own words (calibration, continuous moves, steps, putting the camera back, the zoom curve).
  const reasons = Object.entries(response.missing);
  const zoomNarrowsUpTo = response.zoomNarrowsUpTo ?? null;
  return (
    <>
      <KeyValueList
        items={[
          {
            key: 'at',
            label: t('autotrackSettings.measured'),
            value: formatDateTime(response.measuredAt),
          },
          {
            key: 'delay',
            label: t('autotrackSettings.stepDelay'),
            value: seconds(response.stepDelayMs),
          },
          {
            key: 'step',
            label: t('autotrackSettings.stepTime'),
            value: seconds(response.stepTimeMs),
          },
          {
            key: 'continuous',
            label: t('autotrackSettings.continuousDelay'),
            value: seconds(response.continuousDelayMs),
          },
          {
            key: 'pan',
            label: t('autotrackSettings.panSpeeds'),
            value: speeds(response.panSpeeds),
          },
          {
            key: 'tilt',
            label: t('autotrackSettings.tiltSpeeds'),
            value: speeds(response.tiltSpeeds),
          },
          // The zoom curve, on a camera that zooms: fully zoomed in, how many times narrower the picture is. Not measured, its reason is one of the notes.
          ...(zoomNarrowsUpTo !== null || response.missing.zoomCurve !== undefined
            ? [
                {
                  key: 'zoom',
                  label: t('autotrackSettings.zoomNarrowing'),
                  value:
                    zoomNarrowsUpTo === null
                      ? notMeasured
                      : t('autotrackSettings.zoomNarrows', {
                          times: Math.round(zoomNarrowsUpTo * 10) / 10,
                        }),
                },
              ]
            : []),
        ]}
      />
      {reasons.map(([key, reason]) => (
        <SettingNote key={key}>{reason}</SettingNote>
      ))}
    </>
  );
}

/**
 * Return to (`autotrack.return_preset`, per camera only): Home (unset) first, then the camera's presets by name. A saved preset the
 * camera no longer has stays chosen as "Missing preset" until changed (the box goes home meanwhile). A camera with no working home
 * and no presets shows it disabled with why, never hidden. Saved by the card's Save, as its other rows.
 */
function ReturnPresetSetting({
  scope,
  presets,
  caps,
}: {
  scope: SettingsScope;
  /** The camera's presets; null while they are not known (loading, not offered, or the list failed). */
  presets: readonly PtzPreset[] | null;
  caps: PtzCapabilities;
}) {
  const { t } = useTranslation('core');
  const path = 'autotrack.return_preset';
  const stored = scope.stored(path);
  if (!stored) return null;
  const label = t('autotrackSettings.returnTo');
  const value = choiceText(current(scope, path));
  // A preset the camera lost (`missing`) is no return point: the box goes home instead, so it is not offered.
  const usable = (presets ?? []).filter((preset) => !preset.isHome && !preset.missing);
  const options = [
    { value: '', label: t('autotrackSettings.home') },
    ...usable.map((preset) => ({ value: preset.key, label: preset.name })),
  ];
  // Gone once the list came and lacks it, or when the camera lists no presets at all; while the list is on its way the saved key shows as it is.
  const known = presets !== null || !caps.offer.presets;
  const gone = value !== '' && known && !usable.some((preset) => preset.key === value);
  if (value !== '' && !options.some((option) => option.value === value)) {
    options.push({ value, label: gone ? t('autotrackSettings.presetGone') : value });
  }
  const noHome = !caps.homeWorks && !caps.home.supported;
  const noPresets = !caps.offer.presets || (presets !== null && usable.length === 0);
  // Nothing to choose, and nothing saved to clear: off, with why. Why depends on what the camera can do, not only on what is set:
  // a camera that can keep a home or presets has none set yet, and the Presets panel sets them.
  const unavailable = noHome && noPresets && value === '';
  const canKeep = caps.home.settable || caps.offer.setHome || caps.offer.savePreset;
  const note = unavailable
    ? canKeep
      ? t('autotrackSettings.returnNothingSet')
      : t('autotrackSettings.returnUnavailable')
    : gone
      ? t('autotrackSettings.presetGoneNote')
      : undefined;
  return (
    <SettingRow
      kind="choice"
      summary={options.find((option) => option.value === value)?.label ?? ''}
      label={label}
      labelFor="group"
      info={t('autotrackSettings.returnInfo')}
      path={path}
      error={scope.errors[path]}
      note={note}
      {...caption(scope, 'camera', path, label)}
    >
      {(ids) => (
        <Select
          label={label}
          hideLabel
          options={options}
          value={value}
          disabled={unavailable}
          invalid={ids.invalid}
          describedBy={ids.describedBy}
          onChange={(event) => {
            const next = event.target.value;
            if (next === '') {
              // Home is the setting unset: it leaves the camera's layer.
              if (stored.source === 'camera') scope.reset(path);
              else scope.discard([path]);
            } else {
              scope.setDraft(path, { wire: next, complete: true });
            }
          }}
        />
      )}
    </SettingRow>
  );
}

/** The select's value for Everything: never a filter's id (those are never empty and never start with "*"). */
const EVERYTHING = '*everything';

/**
 * Follow automatically (1k D13), for an admin: what starts the camera's follows by itself. Off and Everything first (owner,
 * 2026-11-16: any object of the camera, a person first, with no filter), a hairline, then the filters that cover the camera. A
 * filter writes the `ptz_autotrack` rule on it (the one source of truth, shown on the filter too); Everything is the camera's
 * `autotrack.follow_everything` and takes the rule's place. Each saves at once, the picker off while it does and a refusal marked
 * on it (README rule 23); the camera's settings are read again after, so the card's Save goes on from their new revision. A link
 * always makes a filter with the camera and a person chosen.
 */
function AutoStartRow({ deviceId, scope }: { deviceId: string; scope: SettingsScope }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { isAdmin } = usePermissions();
  const [rule, setRuleHere] = useState<CameraFollowRule | null>(null);
  // What the card reads or saves is also what Live's auto-follow status says (followRules.ts): the panel opens beside the picture.
  const setRule = (next: CameraFollowRule) => {
    setRuleHere(next);
    noteFollowRule(deviceId, next);
  };
  const [busy, setBusy] = useState(false);
  const refusals = useSaveFailures();

  useEffect(() => {
    if (!isAdmin) return;
    let live = true;
    api.getCameraFollowRule(deviceId).then(
      (read) => {
        if (!live) return;
        setRuleHere(read);
        noteFollowRule(deviceId, read);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, deviceId, isAdmin]);

  if (!isAdmin || rule === null) return null;
  const label = t('autotrackSettings.autoStart');
  // The built-in choices, a hairline, the filters (`Select` groups with no label draw only the line).
  const options: SelectOption[] = [
    { value: '', label: t('autotrackSettings.autoStartOff'), group: 'mode' },
    { value: EVERYTHING, label: t('autotrackSettings.autoStartEverything'), group: 'mode' },
    ...rule.filters.map((choice) => ({
      value: choice.filterId,
      label: choice.name,
      group: 'filters',
    })),
  ];
  if (rule.filterId !== null && !options.some((option) => option.value === rule.filterId)) {
    options.push({
      value: rule.filterId,
      label: rule.filterName ?? rule.filterId,
      group: 'filters',
    });
  }
  const make = (
    <Button
      variant="link"
      onClick={() => {
        navigate(cameraPeopleHref(deviceId));
      }}
    >
      {t('autotrackSettings.autoStartMake')}
    </Button>
  );
  const note =
    rule.filterId !== null && !rule.covers ? (
      <>
        {t('autotrackSettings.autoStartUncovered', { filter: rule.filterName ?? '' })} {make}
      </>
    ) : rule.filterId !== null && !rule.on ? (
      <>
        {t('autotrackSettings.autoStartRuleOff')} {make}
      </>
    ) : rule.waitingForReturn ? (
      <>
        {t('autotrackSettings.autoStartWaiting')} {make}
      </>
    ) : rule.filters.length === 0 && !rule.everything ? (
      <>
        {t('autotrackSettings.autoStartNone')} {make}
      </>
    ) : (
      make
    );
  return (
    <SettingRow
      kind="choice"
      summary={
        options.find(
          (option) => option.value === (rule.everything ? EVERYTHING : (rule.filterId ?? '')),
        )?.label ?? ''
      }
      label={label}
      labelFor="group"
      saveFailure={refusals.of('autoStart')}
      info={t('autotrackSettings.autoStartInfo')}
      note={note}
    >
      {(ids) => (
        <>
          <Select
            id={ids.controlId}
            label={label}
            hideLabel
            options={options}
            value={rule.everything ? EVERYTHING : (rule.filterId ?? '')}
            disabled={busy}
            saveFailure={refusals.of('autoStart')}
            onChange={(event) => {
              const next = event.target.value;
              const choice =
                next === EVERYTHING
                  ? { filterId: null, everything: true }
                  : { filterId: next === '' ? null : next };
              const touchesSettings = rule.everything || next === EVERYTHING;
              setBusy(true);
              api.setCameraFollowRule(deviceId, choice).then(
                (saved) => {
                  setBusy(false);
                  setRule(saved);
                  refusals.succeed('autoStart');
                  ids.closeSheet?.();
                  // Everything is a camera setting: its layer has a new revision, read without losing the card's edits.
                  if (touchesSettings) scope.refresh();
                },
                (failure: unknown) => {
                  setBusy(false);
                  refusals.fail('autoStart', label, followRuleRefusalWords(failure));
                  // A refusal may come after part of the change (the box says what is now true): the picker shows the camera as it is.
                  api.getCameraFollowRule(deviceId).then(setRule, () => undefined);
                  if (touchesSettings) scope.refresh();
                },
              );
            }}
          />
          {refusals.announcer}
        </>
      )}
    </SettingRow>
  );
}

/** Whether a camera's response can be measured: it says where it points (or nobody has tested it yet). */
const measurable = (caps: PtzCapabilities) => !caps.tested || caps.canReportPosition;

/** One thing a camera still needs before it follows well, and the way to fix it. */
interface Need {
  key: string;
  fix: string;
  onFix: () => void;
}

/**
 * A camera's Autotrack group, under its PTZ group: the switch; what the camera still needs, each with the way to fix it; its measured
 * response and Measure response; how autotrack moves it and where it goes back to; the two times; the dead zone and the pause after
 * a follow under Advanced.
 */
export function AutotrackGroup({
  deviceId,
  scope,
  caps,
  onResponse,
}: {
  deviceId: string;
  scope: SettingsScope;
  caps: PtzCapabilities;
  /** The measurement finished: the capabilities carry its result from now on. */
  onResponse: (response: PtzResponse) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [measuring, setMeasuring] = useState(false);
  // Measure response asks first: the camera moves for a while, seen by everyone watching and in its recording.
  const [asking, setAsking] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);
  const [presets, setPresets] = useState<readonly PtzPreset[] | null>(null);
  // Detection's rows are drawn only while detection is on somewhere; otherwise it is switched on in Settings › Modules.
  const detectionDrawn = useDetectionShown();
  const response = caps.response ?? null;
  const listsPresets = caps.offer.presets;
  const measureId = `${deviceId}-measure-response`;

  useEffect(() => {
    if (!listsPresets) return;
    let live = true;
    api.listPtzPresets(deviceId).then(
      (answer) => {
        if (live) setPresets(answer.presets);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, deviceId, listsPresets]);

  const measure = () => {
    setRefusal(null);
    setMeasuring(true);
    api.measurePtzResponse(deviceId).then(
      (result) => {
        setMeasuring(false);
        onResponse(result);
      },
      (error: unknown) => {
        setMeasuring(false);
        setRefusal(
          error instanceof ApiError
            ? (error.problem.detail ?? error.problem.title)
            : t('autotrackSettings.unreachable'),
        );
      },
    );
  };

  const needs: Need[] = [];
  if (current(scope, 'detection.enabled') !== true) {
    needs.push({
      key: 'detection',
      fix: t('autotrackSettings.fixDetection'),
      onFix: () => {
        // A focus request for a row that is not drawn would wait for ever.
        if (detectionDrawn) scope.requestFocus('detection.enabled');
        else navigate(moduleHref(DETECTION));
      },
    });
  }
  if (
    // The measurement says the speeds wait for the calibration (what holds Continuous back), or click to move aims with it.
    response?.missing.calibration !== undefined ||
    (caps.moveModes?.includes('absolute') === true &&
      (current(scope, 'ptz.view_pan_share') === null ||
        current(scope, 'ptz.view_tilt_share') === null))
  ) {
    needs.push({
      key: 'calibration',
      fix: t('autotrackSettings.fixCalibration'),
      onFix: () => {
        navigate(calibrateHref(deviceId));
      },
    });
  }
  if (response === null && measurable(caps)) {
    needs.push({
      key: 'response',
      fix: t('autotrackSettings.fixResponse'),
      onFix: () => {
        document.getElementById(measureId)?.focus();
      },
    });
  }
  const on = current(scope, 'autotrack.enabled') === true;
  // Nothing turns the camera (2026-11-15): that is the one need, and it has no fix here; the switch's other needs are moot.
  const cannotTurn = caps.offer.follow === false;
  // Click to move and autotrack turn it by short timed turns: it follows, more roughly.
  const pulses = !cannotTurn && caps.offer.centerApproximate === true;

  return (
    <SettingGroup title={t('autotrackSettings.title')} info={t('autotrackSettings.info')}>
      <AutotrackSwitch
        scope={scope}
        layer="camera"
        experimental={caps.autotrackExperimental === true}
      />
      {on && cannotTurn && <Callout tone="warning">{t('autotrackSettings.cannotTurn')}</Callout>}
      {on && pulses && <SettingNote>{t('autotrackSettings.pulsesNote')}</SettingNote>}
      {on && !cannotTurn && needs.length > 0 && (
        <Callout
          tone="warning"
          action={
            <ActionLinks divided={false} label={t('autotrackSettings.needsLinks')}>
              {needs.map((need) => (
                <Button key={need.key} variant="link" onClick={need.onFix}>
                  {need.fix}
                </Button>
              ))}
            </ActionLinks>
          }
        >
          {t('autotrackSettings.needs', { count: needs.length })}
        </Callout>
      )}
      {measurable(caps) && !cannotTurn && (
        <SettingRow
          label={t('autotrackSettings.response')}
          labelFor="group"
          info={t('autotrackSettings.responseInfo')}
          note={refusal ?? undefined}
        >
          <Button
            id={measureId}
            waiting={measuring}
            aria-haspopup="dialog"
            onClick={() => {
              setAsking(true);
            }}
          >
            {response === null
              ? t('autotrackSettings.measure')
              : t('autotrackSettings.measureAgain')}
          </Button>
        </SettingRow>
      )}
      {asking && (
        // The dialog closes on Start; the Measure button carries the wait (README rule 23).
        <ConfirmDialog
          title={t('autotrackSettings.measureConfirmTitle')}
          confirmLabel={t('autotrackSettings.measureStart')}
          cancelLabel={t('autotrackSettings.measureCancel')}
          onCancel={() => {
            setAsking(false);
          }}
          onConfirm={() => {
            setAsking(false);
            measure();
          }}
        >
          {t('autotrackSettings.measureConfirm')}
        </ConfirmDialog>
      )}
      {response !== null && <ResponseFigures response={response} />}
      <ChoiceSetting
        scope={scope}
        layer="camera"
        path="autotrack.move_mode"
        label={t('autotrackSettings.moveMode')}
        info={t('autotrackSettings.moveModeInfo')}
        choices={autotrackModeChoices(response, choiceText(current(scope, 'autotrack.move_mode')), {
          auto: t('autotrackSettings.modeAuto'),
          steps: t('autotrackSettings.modeSteps'),
          continuous: t('autotrackSettings.modeContinuous'),
          notMeasured: (mode) => t('autotrackSettings.modeNotMeasured', { mode }),
        })}
        look="radios"
      />
      <AutoStartRow deviceId={deviceId} scope={scope} />
      <ReturnPresetSetting scope={scope} presets={presets} caps={caps} />
      <AutotrackTimes scope={scope} layer="camera" />
      <AutotrackAim scope={scope} layer="camera" />
      <AutotrackPreferPeople scope={scope} layer="camera" />
      {caps.offer.followZoom === true && !cannotTurn && (
        <AutotrackZoom scope={scope} layer="camera" />
      )}
      <AutotrackAdvanced scope={scope} layer="camera" open={false} />
    </SettingGroup>
  );
}
