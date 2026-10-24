import { useMemo } from 'react';
import { useBoxFormat } from '../time/boxTime';
import { ZoneClock } from './zoneClock';

/**
 * The clock the timeline and the stage controls write times with: in the box's zone, and in its
 * 24-hour or 12-hour clock and date order. A new clock is made when the box's settings change, so
 * what is drawn follows them; before the box has answered it is the browser's zone, as before.
 */
export function useZoneClock(): ZoneClock {
  const box = useBoxFormat();
  const zone = box?.zone;
  const clockFormat = box?.clockFormat;
  const dateFormat = box?.dateFormat;
  return useMemo(
    () => new ZoneClock(zone, clockFormat && dateFormat ? { clockFormat, dateFormat } : undefined),
    [zone, clockFormat, dateFormat],
  );
}
