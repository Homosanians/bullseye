import type { PrivacyPreset, SettingData } from '../../api/types';

/*
 * The jurisdiction presets' settings in words (1h D12, `JurisdictionPresets`): what each is called,
 * how its values read, and what choosing a preset changes, worked out as the box works it out.
 */

/** A module's setting a preset suggests: its row's words, and what 0 means when it keeps the longest. */
export interface PresetSetting {
  label: string;
  /** 0 keeps it the longest (as long as something else), said in these words; absent: 0 days. */
  zeroWords?: string;
}

/** The modules' own preset settings (`presets.ts`, `PRESET_SETTINGS`), found by file so the core names no module. */
const MODULE_SETTINGS: Readonly<Record<string, PresetSetting>> = Object.entries(
  import.meta.glob<{ PRESET_SETTINGS?: Readonly<Record<string, PresetSetting>> }>(
    '../../modules/*/presets.ts',
    { eager: true },
  ),
)
  .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
  .reduce<Record<string, PresetSetting>>(
    (all, [, module]) => ({ ...all, ...(module.PRESET_SETTINGS ?? {}) }),
    {},
  );

/** The privacy settings a preset suggests, by the words of their rows. */
export const PRESET_LABELS: Readonly<Record<string, string>> = {
  'analysis.unknown_face_days': 'Keep faces of unknown people for',
  ...Object.fromEntries(Object.entries(MODULE_SETTINGS).map(([path, one]) => [path, one.label])),
  'recording.audio': 'Record audio',
};

/** Whether 0 keeps this setting the longest (a module's, such as face vectors kept as long as their objects). */
const zeroIsLongest = (path: string, value: SettingData | null | undefined) =>
  value === 0 && MODULE_SETTINGS[path]?.zeroWords !== undefined;

/** How much a value keeps, as the box ranks it: longer and sound on are higher; indefinite and a module's 0 the longest. */
export function presetRank(path: string, value: SettingData | null | undefined): number {
  if (path === 'recording.audio') return value === true ? 1 : 0;
  if (value === 'indefinite') return Infinity;
  if (zeroIsLongest(path, value)) return Infinity;
  return typeof value === 'number' ? value : Infinity;
}

/** A preset setting's value in words: days, "indefinitely", "as long as their objects", on or off. */
export function presetWords(path: string, value: SettingData | null | undefined): string {
  if (path === 'recording.audio') return value === true ? 'on' : 'off';
  if (value === 'indefinite') return 'indefinitely';
  if (zeroIsLongest(path, value)) return MODULE_SETTINGS[path]?.zeroWords ?? '';
  if (typeof value !== 'number') return '';
  return value === 1 ? '1 day' : `${String(value)} days`;
}

/** One value a preset choice changes on Save. */
export interface PresetChange {
  path: string;
  from: SettingData | null;
  to: SettingData | null;
}

/**
 * What choosing `to` changes when saved, as the box does it (`JurisdictionPresets.Choose`): each
 * value still at its starting value (that of `from`, or with no preset its built-in one) becomes
 * the preset's; a value someone set stays, and one edited in the same save wins.
 */
export function presetChanges(
  from: PrivacyPreset | undefined,
  to: PrivacyPreset | undefined,
  now: (path: string) => SettingData | null | undefined,
  builtIn: (path: string) => SettingData | null | undefined,
  edited: (path: string) => boolean,
): PresetChange[] {
  if (!to) return [];
  return to.values.flatMap((wanted) => {
    const { path } = wanted;
    const value = now(path);
    if (value === undefined || edited(path)) return [];
    const starting = from ? from.values.find((one) => one.path === path)?.value : builtIn(path);
    const rank = presetRank(path, value);
    return rank === presetRank(path, starting) && rank !== presetRank(path, wanted.value)
      ? [{ path, from: value, to: wanted.value }]
      : [];
  });
}
