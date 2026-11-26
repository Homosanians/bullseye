import type { PrivacyPreset, SettingData } from '../../api/types';

/*
 * The jurisdiction presets' settings in words (1h D12, `JurisdictionPresets`): what each is called,
 * how its values read, and what choosing a preset changes, worked out as the box works it out.
 */

/** The privacy settings a preset suggests, by the words of their rows. */
export const PRESET_LABELS: Readonly<Record<string, string>> = {
  'analysis.unknown_face_days': 'Keep faces of unknown people for',
  'analysis.face_embedding_days': 'Keep face vectors of unknown people for',
  'recording.audio': 'Record audio',
};

/** How much a value keeps, as the box ranks it: longer and sound on are higher; indefinite and 0 vectors the longest. */
export function presetRank(path: string, value: SettingData | null | undefined): number {
  if (path === 'recording.audio') return value === true ? 1 : 0;
  if (value === 'indefinite') return Infinity;
  if (path === 'analysis.face_embedding_days' && value === 0) return Infinity;
  return typeof value === 'number' ? value : Infinity;
}

/** A preset setting's value in words: days, "indefinitely", "as long as their objects", on or off. */
export function presetWords(path: string, value: SettingData | null | undefined): string {
  if (path === 'recording.audio') return value === true ? 'on' : 'off';
  if (value === 'indefinite') return 'indefinitely';
  if (path === 'analysis.face_embedding_days' && value === 0) return 'as long as their objects';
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
