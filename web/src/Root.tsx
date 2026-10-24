import { useSyncExternalStore, type ReactNode } from 'react';
import { parseRoute } from './navigation';
import { PublicPlaceholder, type PublicKind } from './screens/PublicPlaceholder';

/** The first segments of the addresses that need no sign-in. */
const PUBLIC_KINDS: Readonly<Record<string, PublicKind>> = {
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
  if (kind !== undefined) return <PublicPlaceholder kind={kind} />;
  return <>{children}</>;
}
