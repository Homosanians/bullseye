import { useEffect, useState } from 'react';
import { useBoxFormat } from '../../time/boxTime';
import { formatLastEvent } from '../format';

const MINUTE_MS = 60_000;

/**
 * "12 minutes ago", kept true by itself: it reads the clock once a minute, so a table that shows
 * it does not have to draw its rows again to move the words on. A dash, read out as "No events
 * yet", for no time.
 */
export function RelativeTime({ at }: { at: string | null }) {
  // Redraws when the box's clock or date format changes.
  useBoxFormat();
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
  if (at === null) return <span aria-label="No events yet">–</span>;
  return <time dateTime={at}>{formatLastEvent(at, now)}</time>;
}
