import { expect, test } from 'vitest';
import { camerasSummary } from './camerasSummary';

const CAMERAS = ['Gate', 'Yard', 'Drive', 'Door', 'Barn', 'Shed', 'Pool'].map((name) => ({
  id: name.toLowerCase(),
  name,
}));

test('every camera is "All" and their count', () => {
  expect(camerasSummary(CAMERAS, [])).toBe('All 7');
});

test('every camera left out is "None"', () => {
  expect(
    camerasSummary(
      CAMERAS,
      CAMERAS.map((camera) => camera.id),
    ),
  ).toBe('None');
});

test('up to three cameras are named, with "and" before the last', () => {
  const keep = (...names: string[]) =>
    CAMERAS.filter((camera) => !names.includes(camera.name)).map((camera) => camera.id);
  expect(camerasSummary(CAMERAS, keep('Yard'))).toBe('Yard');
  expect(camerasSummary(CAMERAS, keep('Gate', 'Yard'))).toBe('Gate and Yard');
  expect(camerasSummary(CAMERAS, keep('Gate', 'Yard', 'Drive'))).toBe('Gate, Yard and Drive');
});

test('more than three are two names and how many more, never a middle dot', () => {
  const words = camerasSummary(CAMERAS, ['pool']);
  expect(words).toBe('Gate, Yard and 4 more');
  expect(words).not.toContain('·');
});

test('a left-out camera that is gone counts for nothing', () => {
  expect(camerasSummary(CAMERAS, ['gone'])).toBe('All 7');
});
