import { expect, test } from 'vitest';
import { NOTIFICATION_TRIGGERS } from '../api/types';

import {
  CAMERA_GROUP,
  CAMERA_STATUS_GROUP,
  SERVER_GROUP,
  classOf,
  classesOf,
  compareDetectionGroups,
  detectionGroupOf,
  detectionGroupWords,
  isDetection,
  kindLabelsInGroup,
  compareGroups,
  groupOf,
  groupStartsOpen,
  groupWords,
  kindLabel,
} from './eventWords';

test('a kind is grouped by where it comes from: the camera, the camera status or the server', () => {
  expect(groupOf('onvif_profile_t', 'alarm')).toBe(CAMERA_GROUP);
  expect(groupOf('onvif_profile_m', 'alarm')).toBe(CAMERA_GROUP);
  expect(groupOf('onvif_profile_t', 'status')).toBe(CAMERA_STATUS_GROUP);
  expect(groupOf('system', 'status')).toBe(SERVER_GROUP);
  // A later source is a group of its own, never folded into another's.
  expect(groupOf('server_motion', 'alarm')).toBe('source:server_motion');
  expect(groupWords('source:server_motion')).toBe('Bullseye motion');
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
  ['vendor.Device/HardwareFailure/StorageFailure', 'SD card failure'],
  ['vendor.Monitoring/OperatingTime/LastClockSynchronization', 'Clock synchronized'],
  ['vendor.Monitoring/OperatingTime/LastReboot', 'Restart'],
  ['vendor.Monitoring/OperatingTime/LastReset', 'Factory reset'],
  ['vendor.Monitoring/ProcessorUsage', 'CPU usage'],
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

test.each([
  ['vendor.RecordingConfig/RecordingConfiguration', 'Recording settings changed'],
  ['vendor.Device/Trigger/Relay', 'Relay output'],
  ['vendor.RuleEngine/CountAggregation/Counter', 'Object count'],
  ['vendor.Media/ProfileChanged', 'Stream profile changed'],
  ['vendor.Some/Unknown/TopicName', 'Topic name'],
])(
  'the topic %s reads %s from the one table, or in plain words as the last resort',
  (kind, words) => {
    expect(kindLabel(kind)).toBe(words);
  },
);

test('search shows detections only: never the server events nor a camera status report', () => {
  const classes = classesOf([
    { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage', class: 'status' },
    { source: 'onvif_profile_t', kind: 'motion', class: 'alarm' },
  ]);
  expect(isDetection(classes, 'onvif_profile_t', 'motion')).toBe(true);
  expect(isDetection(classes, 'onvif_profile_m', 'person')).toBe(true);
  expect(isDetection(classes, 'server_motion', 'motion')).toBe(true);
  expect(isDetection(classes, 'onvif_profile_t', 'vendor.Monitoring/ProcessorUsage')).toBe(false);
  expect(isDetection(classes, 'system', 'storage_problem')).toBe(false);
  // A kind the server has not classed stays: an alarm is never hidden by being new.
  expect(isDetection(classes, 'onvif_profile_t', 'vendor.RuleEngine/New')).toBe(true);
});

test('every kind of a list reads apart, across sources and within one', () => {
  const labels = kindLabelsInGroup([
    { source: 'onvif_profile_t', kind: 'person' },
    { source: 'onvif_profile_m', kind: 'person' },
    { source: 'onvif_profile_t', kind: 'motion' },
    { source: 'onvif_profile_t', kind: 'vendor.RuleEngine/CellMotionDetector/Motion' },
    { source: 'onvif_profile_t', kind: 'vendor.VideoSource/MotionAlarm' },
    { source: 'onvif_profile_t', kind: 'io_input' },
    { source: 'onvif_profile_t', kind: 'vendor.Device/Trigger/DigitalInput' },
    { source: 'onvif_profile_t', kind: 'vendor.Device/IO/VirtualPort' },
    { source: 'onvif_profile_t', kind: 'audio_alarm' },
    { source: 'onvif_profile_t', kind: 'vendor.AudioAnalytics/Audio/DetectedSound' },
  ]);
  expect([...labels.values()]).toEqual([
    'Person (alarm)',
    'Person (analytics)',
    'Motion',
    'Motion (Cell motion detector)',
    'Motion (Video source)',
    'Input signal',
    'Digital input',
    'Virtual input',
    'Audio alarm',
    'Sound detected',
  ]);
  expect(new Set(labels.values()).size).toBe(labels.size);
});

test('each source of detections is a group of its own in search, never pooled', () => {
  const groups = ['server_analytics', 'onvif_profile_m', 'server_motion', 'onvif_profile_t']
    .map(detectionGroupOf)
    .sort(compareDetectionGroups);
  expect(groups.map(detectionGroupWords)).toEqual([
    'Camera alarms',
    'Camera analytics',
    'Bullseye detections',
    'Bullseye motion',
  ]);
});
