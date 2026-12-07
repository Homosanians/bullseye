import { useEffect, useState } from 'react';

/** How long after the zones should have resumed Bullseye is first asked again: its idle check runs once a second. */
export const RESUME_CHECK_MS = 1500;
/** How many times Bullseye is asked again once the countdown has run out; then the chip says "Zones paused". */
export const RESUME_CHECKS = 3;

/**
 * The re-reads of a camera stuck away whose zones resume by themselves (`resumeAt`, on this browser's clock): once the
 * countdown has run out, `reread` asks Bullseye again, RESUME_CHECK_MS after, then twice as long each time while the camera
 * is still away or the read failed (nothing new came back), RESUME_CHECKS times at most. True once they ran out: the chip
 * then says "Zones paused" (a state always ends). The checks are counted for one `resumeAt`: the caller keeps the same value
 * while Bullseye still says it is due, and a new one (someone moved the camera again) starts them afresh. `reread` must be
 * stable.
 */
export function useResumeChecks(
  stuck: boolean,
  resumeAt: number | null,
  reread: () => void,
): boolean {
  const [checked, setChecked] = useState<{ at: number | null; count: number }>({
    at: resumeAt,
    count: 0,
  });
  const count = checked.at === resumeAt ? checked.count : 0;
  useEffect(() => {
    if (!stuck || resumeAt === null || count >= RESUME_CHECKS) return;
    const left = resumeAt - Date.now();
    const wait = left > 0 ? left + RESUME_CHECK_MS : RESUME_CHECK_MS * 2 ** count;
    const timer = setTimeout(() => {
      setChecked({ at: resumeAt, count: count + 1 });
      reread();
    }, wait);
    return () => {
      clearTimeout(timer);
    };
  }, [stuck, resumeAt, count, reread]);
  return stuck && resumeAt !== null && count >= RESUME_CHECKS;
}
