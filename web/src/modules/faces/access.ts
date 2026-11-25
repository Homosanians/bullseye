import type { TFunction } from 'i18next';
import { useFeatureAccess } from '../../api/featureAccess';
import type { FeatureWords } from '../userAccess';
import manifest from './manifest.json';

/*
 * The faces module's words for its feature in the Users panel: its manifest's
 * `userAccess`, in the app's catalog. `web/src/modules/userAccess.ts` finds it by file.
 */

/** The faces feature's name, and what view and manage let a user do. */
export function accessWords(t: TFunction): FeatureWords {
  return {
    name: t('faces.access.name'),
    view: t('faces.access.view'),
    manage: t('faces.access.manage'),
  };
}

/** The faces feature's id, as the manifest declares it. */
export const FACES_FEATURE = manifest.userAccess.feature;

/**
 * The signed-in user's access to faces: `canView` sees the people and the lists, `canManage`
 * enrols, renames and deletes people and changes the lists. Admins have both; anyone else neither
 * until given. The box decides (`FaceReaders`); this shows.
 */
export function useFacesAccess() {
  return useFeatureAccess(FACES_FEATURE);
}
