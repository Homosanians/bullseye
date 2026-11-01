import { expect, test } from 'vitest';
import { decodeWords, decodingSummary } from './systemWords';

test('the decoding summary counts the cameras on each path, hardware first', () => {
  expect(decodingSummary(['software', 'vaapi', null, 'vaapi', 'software'])).toBe(
    'Hardware (VA-API) on 2 cameras, software on 2',
  );
  expect(decodingSummary(['vaapi'])).toBe('Hardware (VA-API) on 1 camera');
  expect(decodingSummary(['software', 'cuda'])).toBe('Software on 1 camera, cuda on 1');
});

test('the decoding summary is Not measured yet when no camera reports a path', () => {
  expect(decodingSummary([])).toBe('Not measured yet');
  expect(decodingSummary([null, null])).toBe('Not measured yet');
});

test('a decode path in words reads inside a sentence', () => {
  expect(decodeWords('vaapi')).toBe('hardware (VA-API)');
  expect(decodeWords('software')).toBe('software');
});
