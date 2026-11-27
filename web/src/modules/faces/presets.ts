import type { PresetSetting } from '../../screens/settings/jurisdiction';

/**
 * Faces' own settings a jurisdiction preset suggests (1h D12), found by file so the core names no
 * module: face vector retention is the module's, and 0 keeps them as long as
 * their objects, the longest.
 */
export const PRESET_SETTINGS: Readonly<Record<string, PresetSetting>> = {
  'analysis.face_embedding_days': {
    label: 'Keep face vectors of unknown people for',
    zeroWords: 'as long as their objects',
  },
};
