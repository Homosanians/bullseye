import type {
  AccessLevel,
  CameraScopeModel,
  FeatureLevel,
  Permission,
  UserSummary,
} from '../../api/types';
import { PRESETS } from './PermissionTree';

/** The permissions a level holds; `custom` holds the ones chosen. */
export function heldBy(level: AccessLevel, chosen: readonly Permission[]): readonly Permission[] {
  return level === 'custom' ? chosen : PRESETS[level];
}

/** What a user's panel shows before anything is changed. */
export interface PanelFields {
  name: string;
  email: string;
  level: AccessLevel;
  permissions: readonly Permission[];
  viewScope: CameraScopeModel;
  editScope: CameraScopeModel;
  features: Readonly<Record<string, FeatureLevel>>;
}

/** What was changed in the panel; a field that was not, or was put back, is absent. */
export type PanelChanges = Partial<PanelFields>;

/** Whether two lists hold the same, in any order. */
function sameSet(one: readonly string[], other: readonly string[]): boolean {
  const held = new Set(one);
  return held.size === new Set(other).size && other.every((each) => held.has(each));
}

function sameScope(one: CameraScopeModel, other: CameraScopeModel): boolean {
  return one.kind === other.kind && sameSet(one.cameras, other.cameras);
}

/**
 * Whether a user may do the same in both: level, permissions, cameras and features. A feature only
 * one of them names came or went with its module, which changes nobody's rights.
 */
export function sameRights(one: UserSummary, other: UserSummary): boolean {
  return (
    one.level === other.level &&
    sameSet(one.permissions, other.permissions) &&
    sameScope(one.viewScope, other.viewScope) &&
    sameScope(one.editScope, other.editScope) &&
    Object.entries(one.features ?? {}).every(
      ([feature, level]) => (other.features?.[feature] ?? level) === level,
    )
  );
}

/** The changes without those that say what the fields say anyway. */
export function withoutPutBack(own: PanelFields, changes: PanelChanges): PanelChanges {
  const left: PanelChanges = {};
  if (changes.name !== undefined && changes.name !== own.name) left.name = changes.name;
  if (changes.email !== undefined && changes.email !== own.email) left.email = changes.email;
  const level = changes.level ?? own.level;
  const permissions = changes.permissions ?? own.permissions;
  // The permissions are the custom level's: the other levels bring their own.
  if (level !== own.level || (level === 'custom' && !sameSet(permissions, own.permissions))) {
    if (changes.level !== undefined) left.level = level;
    if (changes.permissions !== undefined) left.permissions = permissions;
  }
  // With the rights put back, cameras chosen on the way mean nothing where those rights ask for none:
  // an administrator has every camera, and who may not edit changes none.
  const rightsBack = left.level === undefined && left.permissions === undefined;
  const everyCamera = rightsBack && own.level === 'full';
  const editsNone =
    rightsBack && !heldBy(own.level, own.permissions).includes('editDeviceSettings');
  if (!everyCamera && changes.viewScope && !sameScope(changes.viewScope, own.viewScope)) {
    left.viewScope = changes.viewScope;
  }
  if (
    !everyCamera &&
    !editsNone &&
    changes.editScope &&
    !sameScope(changes.editScope, own.editScope)
  ) {
    left.editScope = changes.editScope;
  }
  // A level picked here sets every feature to its default: one picked after it counts as it is.
  const features = Object.entries(changes.features ?? {}).filter(
    ([feature, picked]) => left.level !== undefined || own.features[feature] !== picked,
  );
  if (features.length > 0) left.features = Object.fromEntries(features);
  return left;
}

/** Whether the changes touch what a user may do; a name and an address do not. */
export function touchRights(changes: PanelChanges): boolean {
  return Object.keys(changes).some((field) => field !== 'name' && field !== 'email');
}
