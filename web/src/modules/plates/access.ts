import type { TFunction } from 'i18next';
import { useFeatureAccess } from '../../api/featureAccess';
import type { FeatureWords } from '../userAccess';
import manifest from './manifest.json';

/*
 * The licence plates module's words for its feature in the Users panel (permissions layer 1): its
 * manifest's `userAccess`, in the app's catalog. `web/src/modules/userAccess.ts` finds it by file.
 */

/** The plates feature's name, and what view and manage let a user do. */
export function accessWords(t: TFunction): FeatureWords {
  return {
    name: t('plates.access.name'),
    view: t('plates.access.view'),
    manage: t('plates.access.manage'),
  };
}

/** The plates feature's id, as the manifest declares it. */
export const PLATES_FEATURE = manifest.userAccess.feature;

/**
 * The signed-in user's access to plates (permissions layer 1): `canView` reads the lists and the
 * known vehicles, `canManage` changes them and adds a read to a list. The box decides; this shows.
 */
export function usePlatesAccess() {
  return useFeatureAccess(PLATES_FEATURE);
}
