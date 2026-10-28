import { useSyncExternalStore, type ReactNode } from 'react';
import { MeContext } from './api/permissions';
import { parseRoute } from './navigation';
import { InviteAccept } from './screens/InviteAccept';
import { SharedCase } from './screens/SharedCase';

/** The first segments of the addresses that need no sign-in. */
const PUBLIC_KINDS: Readonly<Record<string, 'share' | 'invite'>> = {
  share: 'share',
  invite: 'invite',
};

function subscribeToHash(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

/**
 * The page's outermost switch: `#/share/<token>` and `#/invite/<token>` are public pages, drawn
 * without the session gate and the app frame (so nothing asks who is signed in, and a visitor
 * with no account is not sent to the sign-in form). Every other address is the app, `children`.
 */
export function Root({ children }: { children: ReactNode }) {
  const hash = useSyncExternalStore(subscribeToHash, () => window.location.hash);
  const kind = PUBLIC_KINDS[parseRoute(hash).areaId];
  // Nobody is signed in here: what a screen shows by permission, it shows to no one.
  if (kind !== undefined) {
    return (
      <MeContext value={null}>{kind === 'invite' ? <InviteAccept /> : <SharedCase />}</MeContext>
    );
  }
  return <>{children}</>;
}
