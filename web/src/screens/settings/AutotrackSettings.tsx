import { useEffect, useState, type ReactNode } from 'react';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import type { PtzCapabilities, PtzPreset, PtzResponse, PtzSpeedStep } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Collapsible } from '../../components/Collapsible';
import { Select } from '../../components/Select';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { navigate } from '../../navigation';
import { formatDateTime } from '../../time/boxTime';
import { calibrateHref } from '../liveAddress';
import { autotrackModeChoices } from './autotrackModes';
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
 * goes back to. Zoom (`autotrack.zoom`) comes with 1k Task 12.
 */

export const AUTOTRACK_INFO =
  'A PTZ camera follows a person or a vehicle by itself, from a click on its live picture or from a filter. A person who takes the camera always wins, and the follow ends.';

export const AUTOTRACK_ENABLED_INFO =
  'Lets a PTZ camera follow a person or a vehicle by itself. It also needs detection on for the camera. Off unless switched on.';

export const AUTOTRACK_RESPONSE_INFO =
  'Times how the camera answers: how long before it starts to move, how long a step takes, and how fast the picture moves at each speed. The camera moves for about twenty seconds; pressing any of its controls ends it. Without it, autotrack moves the camera in steps with standard timings.';

export const AUTOTRACK_MOVE_MODE_INFO =
  'How autotrack moves the camera. Auto turns it at a speed where the response measurement found that works, and moves it in steps otherwise. Steps moves it by an amount, as click to move does. Continuous turns it at a speed; it is offered once the measurement found it works. Set per camera only.';

export const AUTOTRACK_RETURN_INFO =
  'Where the camera goes when a followed target is lost, a follow reaches its longest, or detection stops. After Stop, or when a person takes the camera, it stays where it is.';

export const AUTOTRACK_LOST_AFTER_INFO =
  'How long a followed target may be out of sight before the follow ends and the camera goes back, 1 to 60 seconds.';

export const AUTOTRACK_MAX_DURATION_INFO =
  'The longest a follow lasts before the camera goes back, up to an hour. 0 means no limit.';

export const AUTOTRACK_DEAD_ZONE_INFO =
  'How far from the middle of the picture a followed target may be before the camera moves, as a share of the picture, 0.05 to 0.4. More is calmer; less keeps the target nearer the middle.';

export const AUTOTRACK_COOLDOWN_INFO =
  'After a follow ends and the camera is back, how long before a filter may start the next one, 0 to 600 seconds. A click to follow never waits for it.';

/** Autotrack's settings a camera can take from the global ones. */
export const AUTOTRACK_GLOBAL_PATHS = [
  'autotrack.enabled',
  'autotrack.lost_after',
  'autotrack.max_duration',
  'autotrack.dead_zone',
  'autotrack.cooldown',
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
  const forced =
    ADVANCED_PATHS.some((path) => scope.errors[path] !== undefined) ||
    (scope.focusRequest !== null && ADVANCED_PATHS.includes(scope.focusRequest));
  return (
    <Collapsible title="Advanced" defaultOpen={open} forceOpen={forced}>
      <NumberSetting
        scope={scope}
        layer={layer}
        path="autotrack.dead_zone"
        label="Dead zone"
        info={AUTOTRACK_DEAD_ZONE_INFO}
        unit="0.05 to 0.4"
        min={0.05}
        max={0.4}
        step={0.01}
      />
      <DurationSetting
        scope={scope}
        layer={layer}
        path="autotrack.cooldown"
        label="Pause after"
        info={AUTOTRACK_COOLDOWN_INFO}
        min={0}
        max={600}
      />
    </Collapsible>
  );
}

/** The two times of a follow, globally and on a camera alike. */
function AutotrackTimes({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  return (
    <>
      <DurationSetting
        scope={scope}
        layer={layer}
        path="autotrack.lost_after"
        label="Give up after"
        info={AUTOTRACK_LOST_AFTER_INFO}
        min={1}
        max={60}
      />
      <DurationSetting
        scope={scope}
        layer={layer}
        path="autotrack.max_duration"
        label="Longest follow"
        info={AUTOTRACK_MAX_DURATION_INFO}
        min={0}
        max={3600}
      />
    </>
  );
}

/** Settings › Cameras › Autotrack: what every PTZ camera's follows take unless a camera sets its own. */
export function AutotrackCard({ scope, open = false }: { scope: SettingsScope; open?: boolean }) {
  return (
    <SettingGroup title="Autotrack" info={AUTOTRACK_INFO}>
      <OnOffSetting
        scope={scope}
        layer="global"
        path="autotrack.enabled"
        label="Autotrack"
        info={AUTOTRACK_ENABLED_INFO}
      />
      <AutotrackTimes scope={scope} layer="global" />
      <AutotrackAdvanced scope={scope} layer="global" open={open} />
    </SettingGroup>
  );
}

/** One thing a camera still needs before it follows well, and the way to fix it. */
interface Need {
  key: string;
  fix: string;
  onFix: () => void;
}

/** "a, b and c". */
function joinWords(parts: readonly ReactNode[]): ReactNode[] {
  return parts.flatMap((part, index) => {
    if (index === 0) return [part];
    return [index === parts.length - 1 ? ' and ' : ', ', part];
  });
}

/** Seconds from milliseconds, said as the page says a short time ("0.6 s"). */
const seconds = (ms: number | null) =>
  ms === null ? 'Not measured' : `${String(Math.round(ms / 100) / 10)} s`;

/** An axis's speeds, slowest first, in pictures a second ("0.31 to 1.56 pictures a second, 5 speeds"). */
function speedsText(speeds: readonly PtzSpeedStep[]): string {
  const first = speeds[0];
  const last = speeds.at(-1);
  if (!first || !last) return 'Not measured';
  const round = (value: number) => String(Math.round(value * 100) / 100);
  return speeds.length === 1
    ? `${round(first.imageSpeed)} pictures a second`
    : `${round(first.imageSpeed)} to ${round(last.imageSpeed)} pictures a second, ${String(speeds.length)} speeds`;
}

/** The measured figures, read-only. */
function ResponseFigures({ response }: { response: PtzResponse }) {
  return (
    <KeyValueList
      items={[
        { key: 'at', label: 'Measured', value: formatDateTime(response.measuredAt) },
        { key: 'delay', label: 'Delay before a step', value: seconds(response.stepDelayMs) },
        { key: 'step', label: 'Step time', value: seconds(response.stepTimeMs) },
        {
          key: 'continuous',
          label: 'Delay before turning',
          value: seconds(response.continuousDelayMs),
        },
        { key: 'pan', label: 'Left and right', value: speedsText(response.panSpeeds) },
        { key: 'tilt', label: 'Up and down', value: speedsText(response.tiltSpeeds) },
      ]}
    />
  );
}

/** The preset picker: Home (unset), then the camera's presets; a saved preset that is gone stays shown, marked. */
function ReturnPresetSetting({
  scope,
  presets,
}: {
  scope: SettingsScope;
  presets: readonly PtzPreset[];
}) {
  const path = 'autotrack.return_preset';
  const stored = scope.stored(path);
  if (!stored) return null;
  const value = choiceText(current(scope, path));
  const options = [
    { value: '', label: 'Home' },
    ...presets
      .filter((preset) => !preset.isHome)
      .map((preset) => ({
        value: preset.key,
        label: preset.name,
      })),
  ];
  if (value !== '' && !options.some((option) => option.value === value)) {
    options.push({ value, label: 'A preset that is gone (goes home)' });
  }
  return (
    <SettingRow
      label="Return to"
      labelFor="group"
      info={AUTOTRACK_RETURN_INFO}
      path={path}
      error={scope.errors[path]}
      {...caption(scope, 'camera', path, 'Return to')}
    >
      {(ids) => (
        <Select
          label="Return to"
          hideLabel
          options={options}
          value={value}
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

/** Whether a camera's response can be measured: it says where it points (or nobody has tested it yet). */
const measurable = (caps: PtzCapabilities) => !caps.tested || caps.canReportPosition;

/**
 * A camera's Autotrack group, under its PTZ group: the switch; what the camera still needs, each with the way to fix it; its measured
 * response and Measure response; how autotrack moves it and where it goes back to; the two times; the dead zone and the wait between
 * follows under Advanced.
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
  const api = useApi();
  const [measuring, setMeasuring] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);
  const [presets, setPresets] = useState<readonly PtzPreset[]>([]);
  const response = caps.response ?? null;
  const listsPresets = caps.offer.presets;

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
            : 'The camera could not be reached. Try again.',
        );
      },
    );
  };

  const needs: Need[] = [];
  if (current(scope, 'detection.enabled') !== true) {
    needs.push({
      key: 'detection',
      fix: 'turn on detection',
      onFix: () => {
        scope.requestFocus('detection.enabled');
      },
    });
  }
  if (
    caps.moveModes?.includes('absolute') === true &&
    (current(scope, 'ptz.view_pan_share') === null ||
      current(scope, 'ptz.view_tilt_share') === null)
  ) {
    needs.push({
      key: 'calibration',
      fix: 'calibrate click to move',
      onFix: () => {
        navigate(calibrateHref(deviceId));
      },
    });
  }
  if (response === null && measurable(caps)) {
    needs.push({
      key: 'response',
      fix: 'measure the response',
      onFix: () => {
        document.getElementById(`${deviceId}-measure-response`)?.focus();
      },
    });
  }
  const on = current(scope, 'autotrack.enabled') === true;

  return (
    <SettingGroup title="Autotrack" info={AUTOTRACK_INFO}>
      <OnOffSetting
        scope={scope}
        layer="camera"
        path="autotrack.enabled"
        label="Autotrack"
        info={AUTOTRACK_ENABLED_INFO}
      />
      {on && needs.length > 0 && (
        <Callout tone="warning">
          Still to do for autotrack:{' '}
          {joinWords(
            needs.map((need) => (
              <Button key={need.key} variant="link" onClick={need.onFix}>
                {need.fix}
              </Button>
            )),
          )}
          .
        </Callout>
      )}
      {measurable(caps) && (
        <SettingRow
          label="Response"
          labelFor="group"
          info={AUTOTRACK_RESPONSE_INFO}
          note={refusal ?? undefined}
        >
          <Button id={`${deviceId}-measure-response`} waiting={measuring} onClick={measure}>
            {response === null ? 'Measure response' : 'Measure again'}
          </Button>
        </SettingRow>
      )}
      {response !== null && <ResponseFigures response={response} />}
      <ChoiceSetting
        scope={scope}
        layer="camera"
        path="autotrack.move_mode"
        label="How it moves"
        info={AUTOTRACK_MOVE_MODE_INFO}
        choices={autotrackModeChoices(response, choiceText(current(scope, 'autotrack.move_mode')))}
        look="radios"
      />
      <ReturnPresetSetting scope={scope} presets={presets} />
      <AutotrackTimes scope={scope} layer="camera" />
      <AutotrackAdvanced scope={scope} layer="camera" open={false} />
    </SettingGroup>
  );
}
