/**
 * What a form holds once its save is answered, field by field: one changed since it was sent stays
 * and is still to be saved, and every other shows what is stored now, whatever the server or the
 * camera made of it. `sent` is the form as it stood when it was sent.
 */
export function changedSince<T extends object>(now: T, sent: T, stored: T): T {
  const held = { ...stored };
  for (const field of new Set([...Object.keys(now), ...Object.keys(sent)]) as Set<keyof T>) {
    if (now[field] !== sent[field]) held[field] = now[field];
  }
  return held;
}
