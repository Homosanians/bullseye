import { usePermissions } from './permissions';
import type { AccessLevel, FeatureLevel, Me, Permission, UserFeature } from './types';

/*
 * Permissions layer 1: a user's level of each feature, none, view or manage.
 * The box is the truth and refuses what a level does not allow; the app reads the level from the
 * session (`Me.features`) only to show what the box will allow. The core's feature is `cases`; a
 * module names its own in its manifest's `userAccess`, so screens ask here by id and the core names
 * no module.
 */

/** The core's feature: cases. */
export const CASES_FEATURE = 'cases';

const RANK: Readonly<Record<FeatureLevel, number>> = { none: 0, view: 1, manage: 2 };

/** Whether `level` is `needed` or above. */
export function reaches(level: FeatureLevel, needed: FeatureLevel): boolean {
  return RANK[level] >= RANK[needed];
}

/**
 * The user's level of a feature: manage for an administrator, none for nobody, else what the
 * session says. A box from before levels says nothing: such a user views, as they could.
 */
export function featureLevel(me: Me | null, feature: string): FeatureLevel {
  if (me === null) return 'none';
  if (me.isAdmin) return 'manage';
  return me.features?.[feature] ?? 'view';
}

/**
 * A feature's level by preset when nobody chose one, as the box has it (`FeatureRules.DefaultFor`):
 * manage for Full (an admin), the feature's own default for View only and Live only, and for a
 * custom set View only's when it holds Playback and Live only's when it does not. The users panel
 * shows it when a level is picked; what is saved is what the panel shows.
 */
export function featureDefault(
  feature: Pick<UserFeature, 'defaults'>,
  level: AccessLevel,
  permissions: readonly Permission[],
): FeatureLevel {
  switch (level) {
    case 'full':
      return 'manage';
    case 'viewOnly':
      return feature.defaults.viewOnly;
    case 'liveOnly':
      return feature.defaults.liveOnly;
    default:
      return permissions.includes('playback')
        ? feature.defaults.viewOnly
        : feature.defaults.liveOnly;
  }
}

/**
 * The signed-in user's access to a feature: its level, and whether they may look (`canView`) and
 * change (`canManage`). Hiding is only courtesy: the box refuses what the level does not allow.
 */
export function useFeatureAccess(feature: string): {
  level: FeatureLevel;
  canView: boolean;
  canManage: boolean;
} {
  const { me } = usePermissions();
  const level = featureLevel(me, feature);
  return { level, canView: reaches(level, 'view'), canManage: reaches(level, 'manage') };
}
