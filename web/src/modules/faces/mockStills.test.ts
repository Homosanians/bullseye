import { expect, test } from 'vitest';
import { mockStill } from './mockStills';

/* The demo box draws a made-up face for every face crop address, so the Faces screen looks right in the mock. */

test('every face crop of the mock is a drawn picture, and other addresses are not its', async () => {
  for (const path of [
    'api/v1/faces/sightings/face-1/crop',
    'api/v1/faces/unknown-groups/group-1/crop',
    'api/v1/faces/identities/person-a/samples/sample-a1/crop',
  ]) {
    const answer = mockStill(path);
    expect(answer?.status).toBe(200);
    expect(answer?.headers.get('Content-Type')).toBe('image/svg+xml');
    expect(await answer?.text()).toMatch(/^<svg/);
  }
  expect(mockStill('api/v1/plates/reads/read-1/crop')).toBeNull();
  expect(mockStill('api/v1/faces/sightings')).toBeNull();
});
