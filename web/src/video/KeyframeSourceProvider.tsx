import { useEffect, useState, type ReactNode } from 'react';
import { useApi } from '../api/context';
import { canDecodeKeyframes } from './keyframeDecoder';
import {
  browserKeyframeSource,
  KeyframeSourceContext,
  type KeyframeSource,
} from './keyframeSource';

/**
 * Trick play's keyframe source for one signed-in session (placed under `SessionGate`): made when
 * the session's app is, and closed with it, so its kept keyframes, its decoders and what it learnt
 * of the cameras never pass to the next user, whose rights the box checks anew. `off` (the mocked
 * box, which has no keyframes) and a browser without WebCodecs give none: the stills are used.
 */
export function KeyframeSourceProvider({
  off = false,
  make,
  children,
}: {
  off?: boolean;
  /** Makes the source; the browser's own unless a test gives another. */
  make?: () => KeyframeSource;
  children: ReactNode;
}) {
  const api = useApi();
  // One per mount: the provider is keyed by the session, so another user mounts a new one.
  const [source] = useState<KeyframeSource | null>(() =>
    off || (!make && !canDecodeKeyframes()) ? null : make ? make() : browserKeyframeSource(api),
  );
  useEffect(() => {
    // Open while mounted (a development remount closes and opens it again), closed on leaving.
    source?.open();
    return () => {
      source?.close();
    };
  }, [source]);
  return <KeyframeSourceContext value={source}>{children}</KeyframeSourceContext>;
}
