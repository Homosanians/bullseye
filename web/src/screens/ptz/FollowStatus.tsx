import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { CameraFollowRule } from '../../api/types';
import { followRuleOf, noteFollowRule, useFollowRuleOf } from './followRules';
import { followWordOf, useFollowing } from './followWords';
import styles from './ptz.module.css';
import type { FollowControl } from './useFollow';

/*
 * The auto-follow status beside the PTZ controls ("Follow" read as an autotrack switch that was always
 * off). One quiet line in the PTZ controls' row, beside the pad, that says what the camera's Follow automatically is set to and, while a follow
 * runs, what is followed and who started it. The badge on the picture alone says that a follow runs, where an automatic
 * one came from (Everything, a rule) and has Stop: the line never repeats either.
 */

type Translate = ReturnType<typeof useTranslation<'core'>>['t'];

/** What the line knows: the camera's rule (null where this user may not read it) and the follow under way, if any. */
export interface FollowStatusFacts {
  rule: CameraFollowRule | null;
  following: boolean;
  /** The label of what is followed; empty or null where the box did not say. */
  label: string | null;
  /** The person who started the follow under way, where a person did and the box named them. */
  by: string | null;
}

/**
 * The line's words, or null when there is nothing true to say: a user who may not read the rule sees no guessed setting,
 * only a follow under way.
 */
export function followStatusText(facts: FollowStatusFacts, t: Translate): string | null {
  if (facts.following) {
    const label = facts.label === null || facts.label === '' ? 'none' : facts.label;
    return facts.by === null
      ? t('liveFollow.statusFollowing', { label })
      : t('liveFollow.statusFollowingBy', { label, name: facts.by });
  }
  const { rule } = facts;
  if (rule === null) return null;
  if (rule.everything) return t('liveFollow.statusEverything');
  // A rule switched off, or one whose filter no longer covers the camera, starts nothing here.
  if (rule.filterName !== null && rule.on && rule.covers) {
    return t('liveFollow.statusFilter', { filter: rule.filterName });
  }
  return t('liveFollow.statusOff');
}

/**
 * The camera's Follow automatically, read once for an admin (`GET …/ptz/follow/rule` needs ChangeSystemSettings) and kept
 * in the page's store (followRules.ts), which the camera's Autotrack card also writes: a change made in the camera panel
 * beside the picture shows at once, with no polling. Null for anyone else, while it is on its way, or when it could not be read.
 */
export function useCameraFollowRule(deviceId: string, enabled: boolean): CameraFollowRule | null {
  const api = useApi();
  const rule = useFollowRuleOf(deviceId);
  useEffect(() => {
    if (!enabled) return undefined;
    let current = true;
    const asked = followRuleOf(deviceId);
    api.getCameraFollowRule(deviceId).then(
      (read) => {
        // The card saved a choice while this read was on its way: what it saved is newer.
        if (current && followRuleOf(deviceId) === asked) noteFollowRule(deviceId, read);
      },
      () => {
        // Not readable now: the line says only a follow under way.
      },
    );
    return () => {
      current = false;
    };
  }, [api, deviceId, enabled]);
  return enabled ? (rule ?? null) : null;
}

/** The status line itself: plain text, no control and no live region (a follow's start and end are said by the badge's). */
export function FollowStatus({
  deviceId,
  follow,
  rule,
}: {
  deviceId: string;
  follow: FollowControl;
  rule: CameraFollowRule | null;
}) {
  const { t } = useTranslation('core');
  const said = useFollowing(deviceId);
  const word = followWordOf(deviceId)?.change;
  const started = word?.state === 'started' ? word : undefined;
  const following = said || follow.following;
  const text = followStatusText(
    {
      rule,
      following,
      label: follow.label ?? started?.label ?? null,
      by: started?.startedBy === 'person' ? (started.by ?? null) : null,
    },
    t,
  );
  if (text === null) return null;
  return (
    // The slot takes what the row has left, so a long line is cut with an ellipsis rather than pushed off a short stage.
    <div className={styles.followStatusSlot}>
      <p
        className={styles.followStatus}
        // Whole on its tooltip, where a long filter name or a person's name is cut.
        title={following ? text : `${text}. ${t('liveFollow.statusHint')}`}
        data-testid="follow-status"
      >
        {text}
      </p>
    </div>
  );
}
