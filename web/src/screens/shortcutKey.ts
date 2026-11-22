/*
 * Which character a shortcut key stands for, on any keyboard layout (design system rule 27).
 * The character printed on the keycap comes first (`event.key`): a German "+", a French ",", a
 * Dvorak letter each mean what they show. Only a layout that types no Latin character there
 * (Russian: L types "д") falls back to the key's place (`event.code`), read as on a US keyboard.
 */

/** The US character of each place a shortcut may use, for a layout that types another script. */
const US_CHARACTER: Partial<Record<string, string>> = {
  Comma: ',',
  Period: '.',
  BracketLeft: '[',
  BracketRight: ']',
  Equal: '=',
  Minus: '-',
  Semicolon: ';',
  Quote: "'",
  Slash: '/',
  Backslash: '\\',
  Backquote: '`',
};

function usCharacterOf(code: string): string | null {
  if (/^Key[A-Z]$/.test(code)) return code.slice(3).toLowerCase();
  if (/^Digit\d$/.test(code)) return code.slice(5);
  return US_CHARACTER[code] ?? null;
}

/**
 * The shortcut character of a key press, letters in lower case, or null for a named key
 * (Insert, a dead key, Enter): an ASCII character as typed, else the US character of its place.
 */
export function shortcutKey(event: { key: string; code: string }): string | null {
  const { key, code } = event;
  // One character; a named key ("Insert", "Dead") is longer.
  const point = key.codePointAt(0);
  if (point === undefined || String.fromCodePoint(point) !== key) return null;
  if (point >= 0x20 && point <= 0x7e) return key.toLowerCase();
  return usCharacterOf(code);
}
