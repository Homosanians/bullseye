import { expect, test } from 'vitest';
import { isFaceCalibration, isFaceIdentity, isFaceSightingsPage, isPrivacyPresets } from './shapes';

/* The face recognition answers (1h Task 2) as the client checks them before a screen reads them. */

const SIGHTING = {
  id: 'face-1',
  objectId: 'object-face-1',
  camera: 'gate',
  at: '2026-11-04T12:00:00.000Z',
  identity: { id: 'person-a', name: 'Person A' },
  lists: [{ id: 'face-list-staff', name: 'Staff' }],
  method: 'face',
  confidence: 0.82,
  word: 'likely',
  suggestion: null,
  cropUrl: 'api/v1/faces/sightings/face-1/crop',
  quality: 0.42,
  unclear: null,
  matchedSample: null,
  heldAsSample: false,
};

test('a sighting carries its quality and, when unclear, why', () => {
  const unclear = { ...SIGHTING, identity: null, confidence: null, word: null, lists: [] };
  expect(
    isFaceSightingsPage({ items: [{ ...unclear, quality: 0.05, unclear: 'turned' }], next: null }),
  ).toBe(true);
  expect(
    isFaceSightingsPage({
      items: [{ ...unclear, quality: null, unclear: 'low_quality' }],
      next: null,
    }),
  ).toBe(true);
  expect(
    isFaceSightingsPage({ items: [{ ...unclear, quality: null, unclear: 'gone' }], next: null }),
  ).toBe(true);
  expect(isFaceSightingsPage({ items: [{ ...unclear, unclear: 'fuzzy' }], next: null })).toBe(
    false,
  );
  expect(isFaceSightingsPage({ items: [{ ...SIGHTING, quality: 'high' }], next: null })).toBe(
    false,
  );
});

test('a sighting carries its method and confidence word, from the known ones', () => {
  expect(isFaceSightingsPage({ items: [SIGHTING], next: null })).toBe(true);
  const unknown = { ...SIGHTING, identity: null, confidence: null, word: null, lists: [] };
  expect(isFaceSightingsPage({ items: [unknown], next: 'c' })).toBe(true);
  expect(isFaceSightingsPage({ items: [{ ...SIGHTING, method: 'guess' }], next: null })).toBe(
    false,
  );
  expect(isFaceSightingsPage({ items: [{ ...SIGHTING, word: 'certain' }], next: null })).toBe(
    false,
  );
  const suggested = {
    ...unknown,
    method: 'face_crops_body',
    suggestion: { identity: { id: 'person-a', name: 'Person A' }, confidence: 0.47 },
  };
  expect(isFaceSightingsPage({ items: [suggested], next: null })).toBe(true);
  expect(
    isFaceSightingsPage({ items: [{ ...suggested, suggestion: { confidence: 1 } }], next: null }),
  ).toBe(false);
});

test('a person has samples of a known source, and calibration may propose nothing yet', () => {
  const sample = {
    id: 's',
    source: 'sighting',
    sightingId: 'face-1',
    quality: 0.8,
    addedBy: 'admin',
    addedAt: '2026-11-04T12:00:00.000Z',
    cropUrl: 'u',
  };
  const person = {
    id: 'person-a',
    name: 'Person A',
    lists: [],
    samples: [sample],
    createdAt: '2026-11-04T12:00:00.000Z',
  };
  expect(isFaceIdentity(person)).toBe(true);
  expect(isFaceIdentity({ ...person, samples: [{ ...sample, source: 'scraped' }] })).toBe(false);
  const calibration = {
    reviewed: 3,
    wrong: 0,
    proposed: null,
    current: 0.5,
    calibrated: false,
    rule: null,
    lowerNeeds: null,
    calibratedAt: null,
    calibratedThreshold: null,
  };
  expect(isFaceCalibration(calibration)).toBe(true);
  expect(isFaceCalibration({ ...calibration, calibratedAt: '2026-11-20T10:00:00Z' })).toBe(true);
  expect(isFaceCalibration({ ...calibration, calibratedAt: 5 })).toBe(false);
  expect(isFaceCalibration({ ...calibration, calibrated: 'no' })).toBe(false);
  expect(isFaceCalibration({ ...calibration, rule: 'walk' })).toBe(false);
  expect(isFaceCalibration({ ...calibration, rule: 'raise', proposed: 0.35 })).toBe(true);
});

test('the jurisdiction presets carry their values, sources and whether they are verified (1h Task 10)', () => {
  const preset = {
    id: 'eu-gdpr',
    name: 'European Union (GDPR)',
    verified: false,
    hostedSearch: false,
    summary: 'A summary.',
    values: [
      { path: 'analysis.unknown_face_days', value: 3, reason: 'A reason.' },
      { path: 'recording.audio', value: false, reason: 'A reason.' },
    ],
    sources: ['A source'],
  };
  expect(isPrivacyPresets({ notice: 'You are responsible.', presets: [preset] })).toBe(true);
  expect(isPrivacyPresets({ notice: 'n', presets: [{ ...preset, verified: 'no' }] })).toBe(false);
  expect(isPrivacyPresets({ notice: 'n', presets: [{ ...preset, values: [{ path: 'p' }] }] })).toBe(
    false,
  );
  expect(isPrivacyPresets({ presets: [] })).toBe(false);
});
