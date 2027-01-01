import type { SettingData } from '../../api/types';

/** Two formats of the admin's own for the demo (`?samples=1`): a long name, and one the reader cannot read. */
export const SAMPLE_SETTINGS: Readonly<Record<string, SettingData>> = {
  'plates.own_formats': [
    {
      id: 'own-vans',
      name: 'Vans of the neighbours across the road',
      script: 'latin',
      mask: 'L 99 LL',
      sets: [{ name: 'L', characters: 'ABC' }],
    },
    {
      id: 'own-yard',
      name: 'Yard',
      script: 'cyrillic',
      mask: 'L 99 LL',
      sets: [{ name: 'L', characters: 'Ж' }],
    },
  ],
};
