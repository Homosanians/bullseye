/**
 * The slot to suggest for a new preset of a camera that keeps presets in its own slots. Only a
 * suggestion: nothing is written until Save, and the server reads the camera's
 * list back to say which slot it really used.
 *
 * - No slots yet, or slots that are all numbers ("1", "2"): the lowest free number from 1.
 * - Slots that share one prefix before their number ("Preset001", "Preset003"): the same prefix and padding, lowest free number.
 * - Anything else (names, GUIDs, mixed formats): '' and the camera picks.
 *
 * `maxPresets` > 0 caps the number (the camera's node says how many slots it has); with none free the answer is ''.
 */
export function suggestSlot(tokens: readonly string[], maxPresets: number): string {
  const parts: { prefix: string; digits: string }[] = [];
  for (const token of tokens) {
    const match = /^(\D*)(\d+)$/.exec(token.trim());
    if (match === null) return '';
    parts.push({ prefix: match[1] ?? '', digits: match[2] ?? '' });
  }
  const prefix = parts[0]?.prefix ?? '';
  if (parts.some((part) => part.prefix !== prefix)) return '';
  // Zero padding is kept only when every slot has the same width and it shows ("001", not "1" and "12").
  const widths = new Set(parts.map((part) => part.digits.length));
  const padded = widths.size === 1 && parts.some((part) => part.digits.startsWith('0'));
  const width = padded ? (parts[0]?.digits.length ?? 0) : 0;
  const used = new Set(parts.map((part) => Number(part.digits)));
  let number = 1;
  while (used.has(number)) number += 1;
  if (maxPresets > 0 && number > maxPresets) return '';
  return `${prefix}${String(number).padStart(width, '0')}`;
}

/** The preset that holds `slot` now, matched as the camera writes it; a preset the camera no longer lists holds nothing. */
export function slotHolder<Preset extends { token: string | null; missing: boolean }>(
  presets: readonly Preset[],
  slot: string,
): Preset | undefined {
  const wanted = slot.trim();
  if (wanted === '') return undefined;
  return presets.find((preset) => !preset.missing && preset.token === wanted);
}
