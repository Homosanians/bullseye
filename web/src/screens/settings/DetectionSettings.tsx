import { FlaskConical } from 'lucide-react';
import { Badge } from '../../components/Badge';
import { FACE_RECOGNITION_AVAILABLE } from './features';
import { ChecklistSetting, NumberSetting, OnOffSetting, type Layer } from './fields';
import type { SettingsScope } from './useSettingsScope';
import { SERVER_MOTION_PATH } from '../../api/eventRecordPaths';
import { detectOf } from './EventKindSettings';

/**
 * The detection settings with a global value and a camera's override (D20): the Intelligence
 * page's Detection card writes the global layer, a camera panel's Detection group the camera's.
 * The model is the box's alone (`detection.model`, the Intelligence page's model choice).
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

/** The paths the global Detection card edits beyond detection's own: face recognition, once it works. */
export const FACE_PATHS: readonly string[] = FACE_RECOGNITION_AVAILABLE ? [FACE_PATH] : [];

/** The model row's label, shared with the search index. */
export const MODEL_LABEL = 'Detector model';

export const DETECTOR_LABEL_CHOICES = [
  { value: 'person', label: 'Person' },
  { value: 'vehicle', label: 'Vehicle' },
  { value: 'animal', label: 'Animal' },
];

/** `detection.wake`: Always alone, or any of the three others with at least one ticked. */
export const WAKE_CHOICES = [
  { value: 'always', label: 'Always' },
  { value: 'motion', label: 'Motion' },
  { value: 'camera_events', label: 'Camera events' },
  { value: 'sound', label: 'Sound' },
];

/** The choice that stands alone, and what unticking it goes back to (the starting value). */
export const WAKE_ALWAYS = { value: 'always', otherwise: ['motion'] } as const;

/** A wake value in words, for a table cell, a caption or an advice line: "Motion, Camera events". */
export function wakeWords(value: unknown): string {
  const values = Array.isArray(value) ? value.map(String) : [];
  return WAKE_CHOICES.filter((choice) => values.includes(choice.value))
    .map((choice) => choice.label)
    .join(', ');
}

/** What wakes the detector, and what each choice costs (the cost difference is the point). */
export const WAKE_INFO =
  "What wakes the detector. Always: it runs at its frame-rate cap all the time, which costs the most; the capacity estimate counts every camera at that cost. Motion: the server looks for motion itself, so it decodes this camera's sub stream all the time. Camera events: the camera's own motion and object events wake it, and the server decodes only while the camera reports them, which costs the least. Sound: the camera's audio alarm wakes it, at the cost of Camera events. Any of the last three can be ticked together.";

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
      <ChecklistSetting
        scope={scope}
        layer={layer}
        path="detection.wake"
        label={label['detection.wake']}
        info={WAKE_INFO}
        choices={WAKE_CHOICES}
        exclusive={WAKE_ALWAYS}
        keepOne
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
      {/* Only while Bullseye's motion events are on: off, nothing uses it. */}
      {detectOf(scope, SERVER_MOTION_PATH) && (
        <NumberSetting
          scope={scope}
          layer={layer}
          path="detection.motion_event_sensitivity"
          label={label['detection.motion_event_sensitivity']}
          unit=""
          min={1}
          max={100}
        />
      )}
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
 * drawn only once face recognition works (`FACE_RECOGNITION_AVAILABLE`); until then the stored
 * value is kept as it is.
 */
export function FaceRecognitionRow({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  if (!FACE_RECOGNITION_AVAILABLE) return null;
  // When this is switched on, the row must carry the jurisdiction warning beside it: recognising
  // faces is biometric processing, which the jurisdiction preset (General › privacy) may restrict.
  return (
    <OnOffSetting
      scope={scope}
      layer={layer}
      path={FACE_PATH}
      label={FACE_LABEL}
      look="checkbox"
      {...(layer === 'camera' ? { checkboxLabel: 'Recognize faces on this camera' } : {})}
      badge={<Badge icon={FlaskConical}>Labs</Badge>}
      info={FACE_INFO}
    />
  );
}
