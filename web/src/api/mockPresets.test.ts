import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { PROBLEM_BEYOND_PRESET } from './types';

/*
 * The mock's settings take a jurisdiction preset as the box does (1h D12, `JurisdictionPresets`):
 * choosing one sets each privacy value still at its starting value, and a save that keeps something
 * longer than the preset suggests answers 409 until it is confirmed.
 */

async function box() {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  const value = async (path: string, camera?: string) =>
    (camera ? await api.getCameraSettings(camera) : await api.getSettings()).values.find(
      (one) => one.path === path,
    )?.value;
  return { api, value };
}

test('choosing a preset sets only the values still at their starting value', async () => {
  const { api, value } = await box();
  await api.updateSettings({ values: { 'analysis.face_embedding_days': 1 } });
  await api.updateSettings({ values: { 'privacy.jurisdiction': 'eu-gdpr' } });
  expect(await value('analysis.unknown_face_days')).toBe(3);
  // Someone set it: it stays.
  expect(await value('analysis.face_embedding_days')).toBe(1);
  expect(await value('recording.audio')).toBe(false);

  // From one preset to another: what is still at the first preset's value follows the second.
  await api.updateSettings({ values: { 'privacy.jurisdiction': 'us-il-bipa' } });
  expect(await value('analysis.unknown_face_days')).toBe(0);
  expect(await value('analysis.face_embedding_days')).toBe(1);
});

test('a value beyond the preset answers 409 with its field until it is confirmed', async () => {
  const { api, value } = await box();
  await api.updateSettings({ values: { 'privacy.jurisdiction': 'eu-gdpr' } });
  const refused = await api
    .updateSettings({ values: { 'analysis.face_embedding_days': 0, 'recording.audio': true } })
    .then(
      () => null,
      (error: unknown) => error,
    );
  expect(refused).toBeInstanceOf(ApiError);
  const problem = (refused as ApiError).problem;
  expect(problem.status).toBe(409);
  expect(problem.type).toBe(PROBLEM_BEYOND_PRESET);
  expect(problem.errors?.map((entry) => entry.path)).toEqual([
    'analysis.face_embedding_days',
    'recording.audio',
  ]);
  // 0 keeps them as long as their objects: the longest there is.
  expect(problem.errors?.[0]?.message).toBe(
    'Beyond the European Union (GDPR) preset, which suggests 3 days.',
  );
  expect(await value('analysis.face_embedding_days')).toBe(3);

  // Shorter than the preset is never held up, nor is a camera's own value once confirmed.
  await api.updateSettings({ values: { 'analysis.unknown_face_days': 1 } });
  await expect(
    api.updateCameraSettings('yard', { values: { 'analysis.face_embedding_days': 30 } }),
  ).rejects.toBeInstanceOf(ApiError);
  await api.updateCameraSettings('yard', {
    values: { 'analysis.face_embedding_days': 30 },
    confirmBeyondPreset: true,
  });
  expect(await value('analysis.face_embedding_days', 'yard')).toBe(30);
});
