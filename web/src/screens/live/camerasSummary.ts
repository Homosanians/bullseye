/**
 * The words of View options' "Cameras" row: which of the grid's cameras the
 * timeline marks, from the ones this browser leaves out. "All 7", "None", "Gate", "Gate and Yard",
 * "Gate, Yard and Drive", "Gate, Yard and 2 more". A left-out id of a camera that is gone counts
 * for nothing. Commas and "and", never a middle dot.
 */
export function camerasSummary(
  cameras: readonly { id: string; name: string }[],
  hidden: readonly string[],
): string {
  const left = new Set(hidden);
  const shown = cameras.filter((camera) => !left.has(camera.id)).map((camera) => camera.name);
  if (shown.length === cameras.length) return `All ${String(cameras.length)}`;
  if (shown.length === 0) return 'None';
  if (shown.length <= 3) {
    const last = shown[shown.length - 1] ?? '';
    return shown.length === 1 ? last : `${shown.slice(0, -1).join(', ')} and ${last}`;
  }
  return `${shown.slice(0, 2).join(', ')} and ${String(shown.length - 2)} more`;
}
