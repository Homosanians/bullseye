import { expect, test } from 'vitest';
import { NOTIFICATION_TRIGGERS } from '../api/types';
import { kindLabel } from '../screens/logLabels';
import {
  CAMERA_GROUP,
  CAMERA_STATUS_GROUP,
  SERVER_GROUP,
  classOf,
  classesOf,
  compareGroups,
  groupOf,
  groupStartsOpen,
  groupTag,
  groupWords,
} from './eventGroups';

test('a kind is grouped by where it comes from: the camera, the camera status or the server', () => {
  expect(groupOf('onvif_profile_t', 'alarm')).toBe(CAMERA_GROUP);
  expect(groupOf('onvif_profile_m', 'alarm')).toBe(CAMERA_GROUP);
  expect(groupOf('onvif_profile_t', 'status')).toBe(CAMERA_STATUS_GROUP);
  expect(groupOf('system', 'status')).toBe(SERVER_GROUP);
  // A later source is a group of its own, never folded into another's.
  expect(groupOf('server_motion', 'alarm')).toBe('source:server_motion');
  expect(groupWords('source:server_motion')).toBe('Server motion');
  expect(
    ['source:server_motion', SERVER_GROUP, CAMERA_STATUS_GROUP, CAMERA_GROUP].sort(compareGroups),
  ).toEqual([CAMERA_GROUP, CAMERA_STATUS_GROUP, SERVER_GROUP, 'source:server_motion']);
});

test('the groups are named plainly and only camera status starts folded', () => {
  expect([CAMERA_GROUP, CAMERA_STATUS_GROUP, SERVER_GROUP].map(groupWords)).toEqual([
    'Camera',
    'Camera status',
    'Server',
  ]);
  expect(groupStartsOpen(CAMERA_STATUS_GROUP)).toBe(false);
  expect(groupStartsOpen(CAMERA_GROUP)).toBe(true);
  expect(groupTag(CAMERA_GROUP)).toBeNull();
  expect(groupTag(CAMERA_STATUS_GROUP)).toBe('Camera status');
});

test('the server class wins, and an unclassed vendor topic counts as status', () => {
  const classes = classesOf([
    { source: 'onvif_profile_t', kind: 'vendor.RuleEngine/CellMotion', class: 'alarm' },
  ]);
  expect(classOf(classes, 'onvif_profile_t', 'vendor.RuleEngine/CellMotion')).toBe('alarm');
  expect(classOf(classes, 'onvif_profile_t', 'vendor.Monitoring/ProcessorUsage')).toBe('status');
  expect(classOf(classes, 'onvif_profile_t', 'motion')).toBe('alarm');
  expect(classOf(classes, 'system', 'storage_problem')).toBe('status');
});

test('the notification matrix offers the camera alarms and never a status report', () => {
  const camera = NOTIFICATION_TRIGGERS.filter((trigger) => trigger.startsWith('onvif_'));
  expect(camera.length).toBeGreaterThan(0);
  for (const trigger of camera) {
    const dot = trigger.indexOf('.');
    expect(classOf(new Map(), trigger.slice(0, dot), trigger.slice(dot + 1)), trigger).toBe(
      'alarm',
    );
  }
});

test.each([
  ['vendor.Device/HardwareFailure/StorageFailure', 'SD card problem'],
  ['vendor.Monitoring/OperatingTime/LastClockSynchronization', 'Clock sync'],
  ['vendor.Monitoring/OperatingTime/LastReboot', 'Restart'],
  ['vendor.Monitoring/OperatingTime/LastReset', 'Factory reset'],
  ['vendor.Monitoring/ProcessorUsage', 'Processor load'],
  ['vendor.RecordingConfig/JobState', 'Recording job'],
  ['vendor.VideoSource/ImageTooBlurry/AnalyticsService', 'Image too blurry'],
  ['vendor.VideoSource/ImageTooBlurry/ImagingService', 'Image too blurry'],
  ['vendor.videosource/imagetoodark/imagingservice', 'Image too dark'],
  ['vendor.VideoSource/GlobalSceneChange/AnalyticsService', 'Scene change'],
  ['vendor.RuleEngine/CellMotion', 'Cell motion'],
  ['line_cross', 'Line crossing'],
  ['io_input', 'Input signal'],
])('the kind %s reads %s, with no word of where it comes from', (kind, words) => {
  expect(kindLabel(kind)).toBe(words);
});
