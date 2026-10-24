import { createContext, useContext } from 'react';
import type { Me, Permission } from './types';

/**
 * Who is signed in, for the screens that show or hide things by what the user may do. The shell
 * provides it from `Session.me`. Hiding is only courtesy: the server refuses what a user may not do.
 *
 * `undefined` (no shell around, as when one screen is rendered alone) holds back nothing, so a
 * screen's own tests need not sign anyone in; inside the shell it is the user or null (a user
 * whose session is gone), and null may do nothing.
 */
export const MeContext = createContext<Me | null | undefined>(undefined);

/** Whether the user holds a permission; an admin holds them all, and nobody (null) none. */
export function hasPermission(me: Me | null, permission: Permission): boolean {
  return me !== null && (me.isAdmin || me.permissions.includes(permission));
}

/** Whether the user meets what an area or a section asks: nothing, a permission, or being an administrator. */
export function meets(me: Me | null, needs: Permission | 'admin' | undefined): boolean {
  if (needs === undefined) return true;
  return needs === 'admin' ? (me?.isAdmin ?? false) : hasPermission(me, needs);
}

export function usePermissions(): {
  me: Me | null;
  has: (permission: Permission) => boolean;
  isAdmin: boolean;
} {
  const provided = useContext(MeContext);
  if (provided === undefined) return { me: null, has: () => true, isAdmin: true };
  return {
    me: provided,
    has: (permission) => hasPermission(provided, permission),
    isAdmin: provided?.isAdmin ?? false,
  };
}
