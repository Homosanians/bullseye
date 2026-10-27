import { expect, test } from 'vitest';
import { eventRecordPath, isEventRecordPath, parseEventRecordPath } from './eventRecordPaths';
import { settingDefault } from './settingDefaults';

test('a path names a camera source and a kind, and a vendor kind keeps its dots and slashes', () => {
  expect(parseEventRecordPath('events.record.onvif_profile_t.motion')).toEqual({
    source: 'onvif_profile_t',
    kind: 'motion',
  });
  expect(
    parseEventRecordPath('events.record.onvif_profile_t.vendor.RuleEngine/FieldDetector'),
  ).toEqual({
    source: 'onvif_profile_t',
    kind: 'vendor.RuleEngine/FieldDetector',
  });
  expect(eventRecordPath('onvif_profile_m', 'person')).toBe('events.record.onvif_profile_m.person');
});

test.each([
  'events.record.system.camera_offline',
  'events.record.server_motion.motion',
  'events.record.onvif_profile_t',
  'events.record.onvif_profile_t.',
  'events.record.onvif_profile_t.mo tion',
  `events.record.onvif_profile_t.${'a'.repeat(101)}`,
  'retention.total_days',
])('%s is not a path the server takes, and has no default', (path) => {
  expect(isEventRecordPath(path)).toBe(false);
  if (path.startsWith('events.record.')) expect(settingDefault(path)).toBeUndefined();
});

test('every event type a path names is recorded by default', () => {
  expect(settingDefault('events.record.onvif_profile_t.motion')).toBe(true);
});
