/*
 * The server's alert messages are whole sentences; the top bar has room for a few words. This is
 * the one place that maps an alert's stable `kind` (see `HealthAlert` in api/types.ts) to them.
 * A kind from a newer server falls back to the generic label; the panel still shows its message.
 */
export const HEALTH_LABELS: Readonly<Record<string, string>> = {
  'media-core-unreachable': 'Recorder not answering',
  'retention-target-not-met': 'Not enough space for the days asked',
  'camera-not-recorded': 'A camera is not recorded',
};

export const GENERIC_HEALTH_LABEL = 'Needs attention';

export function healthLabel(kind: string): string {
  return Object.hasOwn(HEALTH_LABELS, kind)
    ? (HEALTH_LABELS[kind] ?? GENERIC_HEALTH_LABEL)
    : GENERIC_HEALTH_LABEL;
}
