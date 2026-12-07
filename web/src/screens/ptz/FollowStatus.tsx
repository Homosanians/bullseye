import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { CameraFollowRule } from '../../api/types';
import { followRuleOf, noteFollowRule, useFollowRuleOf } from './followRules';

/*
 * The auto-follow status of the one-camera view (the word "Follow" read as an autotrack switch that was always
 * off). It lives in the Following badge's place at the top right of the big tile (`FollowBadge`), shown without opening
 * PTZ: while nothing is followed, a quiet chip with what the camera's Follow automatically is set to; while a follow runs,
 * the badge and Stop, and beside them only what the badge does not say: the target and who started it.
 */

type Translate = ReturnType<typeof useTranslation<'core'>>['t'];

/**
 * The chip while nothing is followed: what the camera's Follow automatically is set to. Null where the rule is not known
 * (a user who may not read it): no guessed "off".
 */
export function autoFollowText(rule: CameraFollowRule | null, t: Translate): string | null {
  if (rule === null) return null;
  if (rule.everything) return t('liveFollow.statusEverything');
  // A rule switched off, or one whose filter no longer covers the camera, starts nothing here.
  if (rule.filterName !== null && rule.on && rule.covers) {
    return t('liveFollow.statusFilter', { filter: rule.filterName });
  }
  return t('liveFollow.statusOff');
}

/**
 * The words of a camera stuck away (its position unknown, its zones paused), said off the picture (`ZonesStatus`): how long
 * until Bullseye resumes its zones by itself, in m:ss rounded up (never 0:00 while there is still a wait), "Resuming zones" once it has run out, or "Zones paused" when
 * nothing counts down (`left` null).
 */
export function zonesPausedText(left: number | null, t: Translate): string {
  if (left === null) return t('liveFollow.zonesPaused');
  // Run out: Bullseye resumes the zones at its next idle check (a second at most), so never "0:00".
  if (left <= 0) return t('liveFollow.zonesResuming');
  const seconds = Math.ceil(left / 1000);
  const time = `${String(Math.floor(seconds / 60))}:${String(seconds % 60).padStart(2, '0')}`;
  return t('liveFollow.zonesResumeIn', { time });
}

/**
 * Beside the Following badge while a follow runs: the target and, where a person started it and the box named them, who.
 * Never "Following" again, never Everything or the rule (the badge says those); null when nothing new is known.
 */
export function followDetailText(
  label: string | null,
  by: string | null,
  t: Translate,
): string | null {
  const known = label !== null && label !== '';
  if (!known && by === null) return null;
  if (!known) return t('liveFollow.detailBy', { name: by ?? '' });
  return by === null
    ? t('liveFollow.detailTarget', { label })
    : t('liveFollow.detailTargetBy', { label, name: by });
}

/**
 * The camera's Follow automatically for an admin (`GET …/ptz/follow/rule` needs ChangeSystemSettings), kept in the page's
 * store (followRules.ts), which the camera's Autotrack card and the filter's rules also write: a change made in the camera
 * panel beside the picture shows at once. Read when the store does not know it, and again when the tab comes back into
 * view; nothing is polled. Null for anyone else, while it is on its way, or when it could not be read.
 */
export function useCameraFollowRule(deviceId: string, enabled: boolean): CameraFollowRule | null {
  const api = useApi();
  const rule = useFollowRuleOf(deviceId);
  const missing = rule === undefined;
  const [visits, setVisits] = useState(0);
  /** The `visits` of the last read: a known rule is read again only when the tab came back since. */
  const readAt = useRef(-1);

  useEffect(() => {
    if (!enabled) return undefined;
    const look = () => {
      if (document.visibilityState === 'visible') setVisits((count) => count + 1);
    };
    document.addEventListener('visibilitychange', look);
    return () => {
      document.removeEventListener('visibilitychange', look);
    };
  }, [enabled]);

  useEffect(() => {
    if (!enabled) return undefined;
    if (!missing && readAt.current === visits) return undefined;
    readAt.current = visits;
    let current = true;
    const asked = followRuleOf(deviceId);
    api.getCameraFollowRule(deviceId).then(
      (read) => {
        // The card saved a choice while this read was on its way: what it saved is newer.
        if (current && followRuleOf(deviceId) === asked) noteFollowRule(deviceId, read);
      },
      () => {
        // Not readable now: only a follow under way is said.
      },
    );
    return () => {
      current = false;
    };
  }, [api, deviceId, enabled, missing, visits]);

  return enabled ? (rule ?? null) : null;
}
