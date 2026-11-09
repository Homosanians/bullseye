import { FlaskConical } from 'lucide-react';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { Badge } from '../../components/Badge';
import type { AloneOrSomeRule } from '../../components/checklistRules';
import { contributionsAt } from '../../modules/contributions';
import { useDetectionShown } from '../../modules/detection/detection';
import { useModuleOn, useModules } from '../../modules/useModules';
import {
  aloneOrSomeShort,
  aloneOrSomeWords,
  AloneOrSomeSetting,
  ChecklistSetting,
  current,
  NumberSetting,
  OnOffSetting,
  type AloneOrSomeShape,
  type Layer,
} from './fields';
import type { SettingsScope } from './useSettingsScope';

/**
 * The detection settings with a global value and a camera's override (D20): the Intelligence
 * page's Detection card writes the global layer, a camera panel's Detection group the camera's.
 * The model is the box's alone (`detection.model`, the Intelligence page's model choice). The
 * motion event sensitivity is listed here for the camera scopes, but drawn in Settings › Events
 * under Bullseye motion.
 */
export const DETECTION_PATHS = [
  'detection.enabled',
  'detection.labels',
  'detection.wake',
  'detection.motion_sensitivity',
  'detection.motion_lookback_seconds',
  'detection.motion_event_sensitivity',
  'detection.rate_fps',
  'detection.min_score',
  'detection.min_box_height',
  'detection.ptz_away_alerts',
] as const;

export const MODEL_PATH = 'detection.model';

/** Face recognition: a global value and a camera's override, drawn with detection. */
export const FACE_PATH = 'analysis.face_recognition';

/** The face row's label, shared with the search index. */
export const FACE_LABEL = 'Face recognition';

export const FACE_INFO = 'Off unless switched on. Each camera can switch it on or off for itself.';

/** The paths the global Detection card edits beyond detection's own: face recognition, drawn while its module is on. */
export const FACE_PATHS: readonly string[] = [FACE_PATH];

/** The model row's label, shared with the search index. */
export const MODEL_LABEL = 'Detector model';

export const DETECTOR_LABEL_CHOICES = [
  { value: 'person', label: 'Person' },
  { value: 'vehicle', label: 'Vehicle' },
  { value: 'animal', label: 'Animal' },
];

/**
 * `detection.wake` on the wire: one list of words, `["always"]` alone or some of the sources
 * (the server refuses always with any other). The screen shows it as two choices, Always or
 * "When woken by", the sources ticked under the second; `AloneOrSome` maps it.
 */
export const WAKE_RULE: AloneOrSomeRule = {
  alone: 'always',
  otherwise: ['motion'],
  order: ['motion', 'camera_events', 'sound'],
};

/** Every wake value on the wire, Always first: the order a stored value is read in. */
export const WAKE_VALUES: readonly string[] = [WAKE_RULE.alone, ...WAKE_RULE.order];

/** The words of `detection.wake` (the core catalog's `detectionWake`), and its value in words. */
export function useWake(): {
  shape: AloneOrSomeShape;
  /** "Always", "Motion, camera events, sound", "Not woken": a caption, an advice line, a title. */
  words: (value: unknown) => string;
  /** "Always", "Camera events", "2 sources", "All sources", "Not woken": one line of a table cell. */
  short: (value: unknown) => string;
  /** What wakes the detector, and what each choice costs (the cost difference is the point). */
  info: string;
} {
  const { t } = useTranslation('core');
  return useMemo(() => {
    const shape: AloneOrSomeShape = {
      rule: WAKE_RULE,
      aloneLabel: t('detectionWake.always'),
      someLabel: t('detectionWake.whenWokenBy'),
      choices: [
        { value: 'motion', label: t('detectionWake.motion') },
        { value: 'camera_events', label: t('detectionWake.cameraEvents') },
        { value: 'sound', label: t('detectionWake.sound') },
      ],
      keepOne: true,
      keepOneReason: t('detectionWake.keepOne'),
    };
    return {
      shape,
      words: (value: unknown) => aloneOrSomeWords(value, shape, t('detectionWake.notWoken')),
      short: (value: unknown) =>
        aloneOrSomeShort(value, shape, {
          none: t('detectionWake.notWoken'),
          all: t('detectionWake.allSources'),
          count: (count) => t('detectionWake.sources', { count }),
        }),
      info: t('detectionWake.info'),
    };
  }, [t]);
}

export const RATE_INFO =
  'The most frames a second the detector looks at on a camera, 1 to 10. Each frame costs one inference: a lower cap lets the server analyse more cameras.';

export const LABELS_INFO =
  'What the detector reports. With none ticked it reports nothing, and only motion is recorded.';

/** The labels of the rows, shared with the search index. */
export const DETECTION_LABELS: Readonly<Record<(typeof DETECTION_PATHS)[number], string>> = {
  'detection.enabled': 'Object detection',
  'detection.labels': 'Look for',
  'detection.wake': 'Woken by',
  'detection.motion_sensitivity': 'Motion sensitivity',
  'detection.motion_lookback_seconds': 'Look back on motion',
  'detection.motion_event_sensitivity': 'Motion event sensitivity',
  'detection.rate_fps': 'Frames a second, at most',
  'detection.min_score': 'Least score',
  'detection.min_box_height': 'Smallest object',
  'detection.ptz_away_alerts': 'Alerts while a PTZ camera is away',
};

interface DetectionRowsProps {
  scope: SettingsScope;
  layer: Layer;
  /** False for a camera without PTZ: the row about a PTZ camera away from home is left out. */
  ptz?: boolean;
}

/**
 * The rows of the detection settings, one implementation for both layers: the global Detection
 * card and a camera's Detection group show the same rows with the same words. Not drawn while
 * detection is off on every camera (1f Task 4, Q8): its switch is then on Settings › Modules.
 */
export function DetectionRows(props: DetectionRowsProps) {
  return useDetectionShown() ? <DrawnDetectionRows {...props} /> : null;
}

/**
 * Whether a Detection group has anything to draw at a contribution target: detection's own rows,
 * the face row, or a module's contributed rows (plates' switch on a camera, with detection off).
 */
export function useDetectionGroupDrawn(target: string): boolean {
  const shown = useDetectionShown();
  const faces = useModuleOn('faces');
  const modules = useModules();
  return shown || faces || contributionsAt(modules, target).length > 0;
}

function DrawnDetectionRows({ scope, layer, ptz = true }: DetectionRowsProps) {
  const label = DETECTION_LABELS;
  const wake = useWake();
  const { t } = useTranslation('core');
  const wakeNow = current(scope, 'detection.wake');
  const wokenByMotion = Array.isArray(wakeNow) && wakeNow.includes('motion');
  return (
    <>
      <OnOffSetting
        scope={scope}
        layer={layer}
        path="detection.enabled"
        label={label['detection.enabled']}
      />
      <ChecklistSetting
        scope={scope}
        layer={layer}
        path="detection.labels"
        label={label['detection.labels']}
        info={LABELS_INFO}
        choices={DETECTOR_LABEL_CHOICES}
      />
      <AloneOrSomeSetting
        scope={scope}
        layer={layer}
        path="detection.wake"
        label={label['detection.wake']}
        info={wake.info}
        shape={wake.shape}
        format={wake.words}
      />
      <NumberSetting
        scope={scope}
        layer={layer}
        path="detection.motion_sensitivity"
        label={label['detection.motion_sensitivity']}
        unit=""
        min={1}
        max={100}
      />
      {/* It does something only where the box's own motion wakes the detector; the global card lists it for every camera. */}
      {(layer === 'global' || wokenByMotion) && (
        <NumberSetting
          scope={scope}
          layer={layer}
          path="detection.motion_lookback_seconds"
          label={label['detection.motion_lookback_seconds']}
          info={t('detectionLookback.info')}
          unit={t('detectionLookback.unit')}
          min={0}
          max={3}
          step="any"
        />
      )}
      {/* Bullseye motion's event sensitivity is an option of its events: Settings › Events. */}
      <NumberSetting
        scope={scope}
        layer={layer}
        path="detection.rate_fps"
        label={label['detection.rate_fps']}
        info={RATE_INFO}
        unit="fps"
        min={1}
        max={10}
      />
      <NumberSetting
        scope={scope}
        layer={layer}
        path="detection.min_score"
        label={label['detection.min_score']}
        unit=""
        min={0.3}
        max={0.85}
        step={0.05}
      />
      <NumberSetting
        scope={scope}
        layer={layer}
        path="detection.min_box_height"
        label={label['detection.min_box_height']}
        unit="%"
        min={0}
        max={30}
        step="any"
      />
      {ptz && (
        <OnOffSetting
          scope={scope}
          layer={layer}
          path="detection.ptz_away_alerts"
          label={label['detection.ptz_away_alerts']}
        />
      )}
    </>
  );
}

/**
 * The face recognition row, for the global Detection card and a camera's Detection group. It is
 * drawn only while the faces module is on (it arrives in 1h); until then the stored
 * value is kept as it is.
 */
export function FaceRecognitionRow({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const on = useModuleOn('faces');
  if (!on) return null;
  // When this is switched on, the row must carry the jurisdiction warning beside it: recognising
  // faces is biometric processing, which the jurisdiction preset (General › privacy) may restrict.
  return (
    <OnOffSetting
      scope={scope}
      layer={layer}
      path={FACE_PATH}
      label={FACE_LABEL}
      badge={<Badge icon={FlaskConical}>Labs</Badge>}
      info={FACE_INFO}
    />
  );
}

/** Weaker detections (filters rework F7): the box's alone, so only the global Detection card draws them. */
export const WEAK_PATHS = [
  'detection.keep_weak',
  'detection.weak_floor',
  'detection.weak_days',
] as const;

/**
 * Keep weaker detections (below a camera's least score), and under it while on the floor they are
 * kept down to and how long (an admin setting, off by default; only a filter's label
 * condition with a confidence below the least score finds them).
 */
export function WeakDetectionRows({ scope }: { scope: SettingsScope }) {
  return useDetectionShown() ? <DrawnWeakDetectionRows scope={scope} /> : null;
}

function DrawnWeakDetectionRows({ scope }: { scope: SettingsScope }) {
  const { t } = useTranslation('core');
  return (
    <OnOffSetting
      scope={scope}
      layer="global"
      path="detection.keep_weak"
      label={t('detectionWeak.keep')}
      info={t('detectionWeak.keepInfo')}
    >
      <NumberSetting
        scope={scope}
        layer="global"
        path="detection.weak_floor"
        label={t('detectionWeak.floor')}
        info={t('detectionWeak.floorInfo')}
        unit=""
        min={0.1}
        max={0.3}
        step={0.05}
      />
      <NumberSetting
        scope={scope}
        layer="global"
        path="detection.weak_days"
        label={t('detectionWeak.days')}
        info={t('detectionWeak.daysInfo')}
        unit={t('detectionWeak.daysUnit')}
        min={1}
        max={3650}
      />
    </OnOffSetting>
  );
}
