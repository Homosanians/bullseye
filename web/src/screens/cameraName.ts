/** The longest name a camera is adopted under: the box refuses more. */
export const ADOPT_NAME_LIMIT = 64;

/**
 * The name to store each camera under, or null to keep the one it gave itself: a name that is
 * taken, by a device or by an earlier camera of the batch, gets " 2", " 3" and so on.
 */
export function chooseNames(names: string[], existing: string[]): (string | null)[] {
  const taken = new Set(existing.map((name) => name.toLowerCase()));
  return names.map((base) => {
    let name = base;
    for (let number = 2; taken.has(name.toLowerCase()); number += 1) {
      name = `${base} ${String(number)}`;
    }
    taken.add(name.toLowerCase());
    return name === base ? null : name;
  });
}

/**
 * What is wrong with a name typed for a camera, or null: it is trimmed, not empty, at most
 * `ADOPT_NAME_LIMIT` characters, free of control characters, and not one of `taken` (the names of
 * the devices there are and of the other cameras of the batch), whatever the case.
 */
export function nameProblem(name: string, taken: readonly string[]): string | null {
  const trimmed = name.trim();
  if (trimmed === '') return 'Give the camera a name.';
  if (trimmed.length > ADOPT_NAME_LIMIT) {
    return `Use a name of up to ${String(ADOPT_NAME_LIMIT)} characters.`;
  }
  // eslint-disable-next-line no-control-regex
  if (/[\u0000-\u001f\u007f-\u009f]/.test(trimmed))
    return 'Use letters, digits and punctuation only.';
  const lower = trimmed.toLowerCase();
  if (taken.some((other) => other.trim().toLowerCase() === lower)) {
    return 'Another camera already has this name.';
  }
  return null;
}
