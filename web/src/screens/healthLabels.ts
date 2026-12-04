import { english } from '../i18n/generated/english';

type HealthLabelKey = keyof typeof english.core.healthLabels;

/**
 * A label kept in the catalog (`core:healthLabels.*`). The map below is read outside React, with no translation function at hand, so it takes the English
 * message; the key is written whole so the catalog's checks see it used.
 */
function catalogLabel(key: `healthLabels.${HealthLabelKey}`): string {
  return english.core.healthLabels[key.slice('healthLabels.'.length) as HealthLabelKey];
}

/*
 * The server's alert messages are whole sentences; the top bar has room for a few words. This is
 * the one place that maps an alert's stable `kind` (`ALERT_KINDS` in api/types.ts) to them.
 * A kind from a newer server falls back to the generic label; the panel still shows its message.
 */
export const HEALTH_LABELS: Readonly<Record<string, string>> = {
  'media-core-unreachable': 'Recorder not answering',
  'camera-needs-login': 'A camera needs its login',
  'camera-refused': 'A camera was refused',
  'camera-not-recorded': 'A camera is not recorded',
  'camera-certificate-changed': "A camera's certificate changed",
  'camera-certificate-untrusted': "A camera's certificate is not trusted",
  'ptz-stop-failing': 'A camera may not stop moving',
  'case-locks-unsupported': 'Case footage is not protected',
  'camera-events-failing': "A camera's events stopped",
  'camera-offline': 'A camera is offline',
  'camera-reconnecting': 'A camera is reconnecting',
  // Recording health: open problems kept as system events.
  'camera-stream-down': catalogLabel('healthLabels.cameraStreamDown'),
  'camera-stream-flapping': catalogLabel('healthLabels.cameraStreamFlapping'),
  'recording-degraded': catalogLabel('healthLabels.recordingDegraded'),
  'recording-gaps': catalogLabel('healthLabels.recordingGaps'),
  'cameras-down-together': catalogLabel('healthLabels.camerasDownTogether'),
  'camera-clock-drift': "A camera's clock is off",
  'camera-clock-refused': "A camera's clock cannot be set",
  'configuration-refused': 'Changes were refused',
  'configuration-replacement-held': 'Recorder waits for a confirmation',
  'database-behind-media-core': 'Configuration was restored',
  'settings-unreadable': 'Some settings cannot be read',
  'camera-record-damaged': 'A camera record is damaged',
  'retention-target-not-met': 'Not enough space for the days asked',
  'disk-too-slow': 'Disk too slow',
  'storage-failing': 'Storage is failing',
  'stream-stopped': 'A stream has stopped',
  'filesystem-unreadable': 'Recordings cannot be read',
  'index-rebuilt': 'Recordings index rebuilt',
  'retention-policy-invalid': 'Retention cannot be applied',
  // Said under both strategies, so it names no days: the automatic retention asks for none.
  'retention-limit-not-met': 'Footage is over the space limit',
  'retention-locked-exceeds-limit': 'Locked footage fills the space',
  'retention-limit-unreachable': 'Space limit cannot be kept',
  'retention-delete-failed': 'Old footage cannot be deleted',
  'saved-configuration-unreadable': 'Recorder lost its saved settings',
  'index-row-invalid': 'Recordings index has a bad entry',
  'configuration-not-saved': 'Recorder could not save its settings',
  'write-queue-budget-too-small': 'Write queue too small for a camera',
  'index-incomplete': 'Recordings cannot all be read',
  'analysis-feed-unavailable': "Detection can't receive video",
  'retention-short-history': 'Short recording history',
  'camera-clock-rate-corrected': 'Camera clock corrected',
  'retention-event-target-not-met': 'Event footage target not met',
  'mail-failing': 'Mail is not being sent',
  'ai-model-refused': 'Detection model or camera refused',
  'ai-module-stuck': 'An AI module is stuck',
  'ai-module-over-usual': 'An AI module works far over its usual load',
  'logs-database-refused': 'Event and audit logs are off',
};

export const GENERIC_HEALTH_LABEL = 'Needs attention';

export function healthLabel(kind: string): string {
  return Object.hasOwn(HEALTH_LABELS, kind)
    ? (HEALTH_LABELS[kind] ?? GENERIC_HEALTH_LABEL)
    : GENERIC_HEALTH_LABEL;
}
