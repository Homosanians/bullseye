import { useEffect, useState } from 'react';
import { formatLastEvent } from '../format';

const MINUTE_MS = 60_000;

/**
 * "12 minutes ago", kept true by itself: it reads the clock once a minute, so a table that shows
 * it does not have to draw its rows again to move the words on. "None" for no time.
 */
export function RelativeTime({ at }: { at: string | null }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (at === null) return;
    const timer = setInterval(() => {
      setNow(Date.now());
    }, MINUTE_MS);
    return () => {
      clearInterval(timer);
    };
  }, [at]);
  const words = formatLastEvent(at, now);
  return at === null ? <>{words}</> : <time dateTime={at}>{words}</time>;
}
