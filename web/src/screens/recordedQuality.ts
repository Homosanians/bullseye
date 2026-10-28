import type { StreamRole } from '../api/types';

/*
 * The viewer's LQ/HQ choice for recordings, by camera: the Playback bar's, and the event and case
 * clip player's, which is the same choice. Kept for the page's life (a reload forgets it, as it
 * forgets the choice of live), apart from live's own. Without a choice a recording plays high
 * quality (main) where it has footage, and low quality over a hole of it.
 */
const chosen = new Map<string, StreamRole>();

/** The quality the viewer picked for a camera's recordings, or undefined: Auto. */
export function recordedChoice(cameraId: string): StreamRole | undefined {
  return chosen.get(cameraId);
}

export function rememberRecordedChoice(cameraId: string, role: StreamRole): void {
  chosen.set(cameraId, role);
}

/** The quality wanted for a camera's recordings: the viewer's pick, else main where the camera has it. */
export function wantedRecordedRole(
  cameraId: string,
  roles: readonly StreamRole[],
  picked: StreamRole | undefined = recordedChoice(cameraId),
): StreamRole {
  if (picked !== undefined && roles.includes(picked)) return picked;
  return roles.includes('main') ? 'main' : 'sub';
}

/** For tests: forgets every choice. */
export function forgetRecordedChoices(): void {
  chosen.clear();
}
