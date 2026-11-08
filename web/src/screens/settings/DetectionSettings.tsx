import { FlaskConical } from 'lucide-react';
import { Badge } from '../../components/Badge';
import { useModuleOn } from '../../modules/useModules';
import {
  aloneOrSomeWords,
  AloneOrSomeSetting,
  ChecklistSetting,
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

/** What can wake the detector besides Always: any of them together, at least one. */
export const WAKE_SOURCES = [
  { value: 'motion', label: 'Motion' },
  { value: 'camera_events', label: 'Camera events' },
  { value: 'sound', label: 'Sound' },
];

/** Why the last source ticked cannot be unticked: in the (i) and read out with the disabled box. */
export const WAKE_KEEP_ONE = 'At least one source stays on; choose Always to analyse all the time.';

/**
 * `detection.wake` on the wire: one list of words, `["always"]` alone or some of the sources
 * (the server refuses always with any other). The screen shows it as two choices, Always or
 * "When woken by", the sources ticked under the second; `AloneOrSome` maps it.
 */
export const WAKE_SHAPE: AloneOrSomeShape = {
  rule: {
    alone: 'always',
    otherwise: ['motion'],
    order: WAKE_SOURCES.map((source) => source.value),
  },
  aloneLabel: 'Always',
  someLabel: 'When woken by',
  choices: WAKE_SOURCES,
  keepOne: true,
  keepOneReason: WAKE_KEEP_ONE,
};

/** Every wake value on the wire, Always first: the order a stored value is read in, and the search index's words. */
export const WAKE_CHOICES = [{ value: 'always', label: 'Always' }, ...WAKE_SOURCES];

/** A wake value in words, for a table cell, a caption or an advice line: "Always", "Motion, camera events". */
export function wakeWords(value: unknown): string {
  return aloneOrSomeWords(value, WAKE_SHAPE, 'Not woken');
}

/** What wakes the detector, and what each choice costs (the cost difference is the point). */
export const WAKE_INFO = `What wakes the detector. Always: it runs at its frame-rate cap all the time, which costs the most; the capacity estimate counts every camera at that cost. Motion: the server looks for motion itself, so it decodes this camera's sub stream all the time. Camera events: the camera's own motion and object events wake it, and the server decodes only while the camera reports them, which costs the least. Sound: the camera's audio alarm wakes it, at the cost of Camera events. Under When woken by, any of the last three can be ticked together. ${WAKE_KEEP_ONE}`;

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
  'detection.motion_event_sensitivity': 'Motion event sensitivity',
  'detection.rate_fps': 'Frames a second, at most',
  'detection.min_score': 'Least score',
  'detection.min_box_height': 'Smallest object',
  'detection.ptz_away_alerts': 'Alerts while a PTZ camera is away',
};

/**
 * The rows of the detection settings, one implementation for both layers: the global Detection
 * card and a camera's Detection group show the same rows with the same words.
 */
export function DetectionRows({
  scope,
  layer,
  ptz = true,
}: {
  scope: SettingsScope;
  layer: Layer;
  /** False for a camera without PTZ: the row about a PTZ camera away from home is left out. */
  ptz?: boolean;
}) {
  const label = DETECTION_LABELS;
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
        info={WAKE_INFO}
        shape={WAKE_SHAPE}
        format={wakeWords}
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
