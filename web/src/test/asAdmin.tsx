import type { ReactNode } from 'react';
import { MeContext } from '../api/permissions';
import { PERMISSIONS, type Me } from '../api/types';

/** An administrator, for tests that render one screen without the shell around it. */
export const ADMIN_ME: Me = {
  id: 'you',
  name: 'Admin',
  email: null,
  level: 'full',
  permissions: [...PERMISSIONS],
  isAdmin: true,
  mustChangePassword: false,
};

/** Provides the signed-in user the shell would: an administrator, or `me` when given. */
export function AsAdmin({ children, me = ADMIN_ME }: { children: ReactNode; me?: Me }) {
  return <MeContext value={me}>{children}</MeContext>;
}
