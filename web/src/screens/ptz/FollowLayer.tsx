import { Focus } from 'lucide-react';
import { useLayoutEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Status } from '../../components/Status';
import type { CameraFollowRule } from '../../api/types';
import { useNow } from '../useNow';
import { autoFollowText, followDetailText, zonesPausedText } from './FollowStatus';
import { followWordOf, useFollowing } from './followWords';
import tile from '../screens.module.css';
import styles from './ptz.module.css';
import type { FollowControl, FollowEnd, FollowTarget } from './useFollow';

type Translate = ReturnType<typeof useTranslation<'core'>>['t'];

/** What the box says as `by` when a rule, not a person, took the camera. */
const RULE = 'a rule';

/** The words of a follow's end, said once; null where the end is no news (this person's own Stop or take-over). */
export function followEndText(end: FollowEnd, t: Translate): string | null {
  if (end.mine) return null;
  switch (end.reason) {
    case 'lost':
      return t('liveFollow.endLost', { label: end.label });
    case 'timeout':
      return t('liveFollow.endTimeout');
    case 'detection_off':
      return t('liveFollow.endDetectionOff');
    case 'ai_gone':
      return t('liveFollow.endAiGone');
    case 'taken_over':
      // The box names the person who took the camera, or says "a rule".
      if (end.by === RULE) return t('liveFollow.endTakenOverRule');
      return end.by === null
        ? t('liveFollow.endTakenOverUnnamed')
        : t('liveFollow.endTakenOver', { name: end.by });
    case 'stopped':
      return end.by === null
        ? t('liveFollow.endStoppedUnnamed')
        : t('liveFollow.endStopped', { name: end.by });
    case 'camera_gone':
      return t('liveFollow.endCameraGone');
    case 'cannot_turn':
      return t('liveFollow.endCannotTurn');
    default:
      return t('liveFollow.endOther');
  }
}

/**
 * The bracket on the followed target: four corners around its box, in the picture's zoom layer so that it moves
 * and scales with a digital zoom, placed by `place` (a point of the picture, 0 to 1, to the layer's pixels). Dashed while
 * the box only predicts where the target is (`matched` false). It never takes the pointer.
 */
export function FollowBracket({
  target,
  label,
  place,
}: {
  target: FollowTarget;
  label: string;
  place: (point: { x: number; y: number }) => { x: number; y: number };
}) {
  const { t } = useTranslation('core');
  const bracket = useRef<HTMLSpanElement>(null);
  const placeNow = useRef(place);
  useLayoutEffect(() => {
    placeNow.current = place;
  });
  const { box } = target;
  useLayoutEffect(() => {
    const element = bracket.current;
    if (!element) return undefined;
    const put = () => {
      const from = placeNow.current({ x: box.x, y: box.y });
      const to = placeNow.current({ x: box.x + box.width, y: box.y + box.height });
      element.style.left = `${String(from.x)}px`;
      element.style.top = `${String(from.y)}px`;
      element.style.width = `${String(Math.max(0, to.x - from.x))}px`;
      element.style.height = `${String(Math.max(0, to.y - from.y))}px`;
    };
    put();
    const layer = element.parentElement;
    if (!layer || typeof ResizeObserver === 'undefined') return undefined;
    const observer = new ResizeObserver(put);
    observer.observe(layer);
    return () => {
      observer.disconnect();
    };
  }, [box.x, box.y, box.width, box.height]);
  return (
    <span
      ref={bracket}
      className={styles.followBracket}
      data-matched={target.matched ? '' : undefined}
      data-testid="follow-bracket"
      role="img"
      aria-label={
        target.matched ? t('liveFollow.target', { label }) : t('liveFollow.targetLost', { label })
      }
    >
      <span className={styles.followCorner} data-corner="tl" />
      <span className={styles.followCorner} data-corner="tr" />
      <span className={styles.followCorner} data-corner="bl" />
      <span className={styles.followCorner} data-corner="br" />
    </span>
  );
}

/** A camera stuck away, as Live's chip says it: when its zones resume by themselves, and the person's word that it is home. */
export interface StuckAway {
  /** When Bullseye resumes the zones by itself, on this browser's clock; null when nothing will (the chip says "Zones paused"). */
  resumeAt: number | null;
  /** "It's home, resume zones" is on its way: the button is busy. */
  busy: boolean;
  onHome: () => void;
}

/**
 * The one chip of a camera stuck away: "Zones resume in 1:23" counting down each second (or "Zones paused"), and "It's home, resume zones"
 * inside it, busy on the button while it runs. No second sentence, nothing beside it that could push the PTZ controls.
 */
function ZonesPausedChip({ away }: { away: StuckAway }) {
  const { t } = useTranslation('core');
  const now = useNow();
  const left = away.resumeAt === null ? null : away.resumeAt - now;
  return (
    <span
      className={`${tile.pictureBadge} ${styles.followChip} ${styles.zonesChip}`}
      data-testid="ptz-position-unknown"
    >
      <span
        className={styles.zonesChipText}
        title={t(left === null ? 'liveFollow.zonesPausedHint' : 'liveFollow.zonesResumeHint')}
      >
        {zonesPausedText(left, t)}
      </span>
      <Button
        variant="secondary"
        busy={away.busy}
        title={t('liveFollow.resumeZonesHint')}
        onClick={away.onHome}
      >
        {t('liveFollow.resumeZones')}
      </Button>
    </span>
  );
}

/**
 * The Following badge at the top right of a camera's tile, for every viewer of the camera: the grid's tiles and
 * the one-camera view alike, from the events socket's word. In the one-camera view a user who may move the camera
 * (`follow`) also has Stop beside it, busy on the button until the box has stopped, and the end of a follow said once in
 * its place. Nothing while nothing is followed.
 */
export function FollowBadge({
  deviceId,
  follow,
  autoFollow = null,
  away,
}: {
  deviceId: string;
  /** The follow of the one-camera view, for a user who may move the camera; undefined on a grid tile. */
  follow?: FollowControl;
  /** The camera's Follow automatically, where this user may read it (an admin); null otherwise: no guessed "off". */
  autoFollow?: CameraFollowRule | null;
  /**
   * The camera's position is unknown: it can't find its way home, so it stays away and its zones are paused. Said in the chip's
   * place while nothing is followed, one chip with the time until its zones resume and "It's home, resume zones" inside it (one-camera view
   * only, for a user with the Ptz permission); undefined while it is known.
   */
  away?: StuckAway;
}) {
  const { t } = useTranslation('core');
  const said = useFollowing(deviceId);
  const following = said || follow?.following === true;
  const word = followWordOf(deviceId)?.change;
  const label = follow?.label ?? word?.label ?? '';
  // A follow a filter started names its rule: "Following (rule: Dune people)"; one the camera's Everything started
  // says so: "Following everything".
  const started = word?.state === 'started' ? word : undefined;
  const everything = started?.startedBy === 'everything';
  const rule = everything ? null : (started?.filterName ?? null);
  const badge = everything
    ? t('liveFollow.badgeEverything')
    : rule === null
      ? t('liveFollow.badge')
      : t('liveFollow.badgeRule', { filter: rule });
  const hint = everything
    ? t('liveFollow.badgeEverythingHint', { label })
    : rule === null
      ? t('liveFollow.badgeHint', { label })
      : t('liveFollow.badgeRuleHint', { label, filter: rule });
  const ended = follow?.ended ?? null;
  const endText = !following && ended !== null ? followEndText(ended, t) : null;
  // The auto-follow status, in the one-camera view only: while nothing is followed, what Follow
  // automatically is set to; while a follow runs, only what the badge does not say, the target and who started it.
  const detail =
    following && follow !== undefined
      ? followDetailText(
          label === '' ? null : label,
          started?.startedBy === 'person' ? (started.by ?? null) : null,
          t,
        )
      : null;
  // A camera stuck away says so before anything else it could say while idle: never silently away.
  const stuck = away !== undefined && !following && endText === null;
  const idle =
    follow !== undefined && !following && endText === null && !stuck
      ? autoFollowText(autoFollow, t)
      : null;
  if (!following && follow === undefined && !stuck) return null;
  return (
    <div
      className={styles.followGroup}
      data-follow-group=""
      data-following={following ? '' : undefined}
      data-stuck={stuck ? '' : undefined}
      data-rule={
        (following && (rule !== null || everything)) || detail !== null || idle !== null || stuck
          ? ''
          : undefined
      }
      data-testid="follow-badge-group"
    >
      {following && (
        <span
          className={`${tile.pictureBadge} ${styles.followBadge}`}
          role="img"
          title={hint}
          aria-label={hint}
          data-testid="follow-badge"
        >
          <Icon icon={Focus} size="xs" />
          <span aria-hidden="true" className={styles.followBadgeText}>
            {badge}
          </span>
        </span>
      )}
      {detail !== null && (
        <span className={`${tile.pictureBadge} ${styles.followChip}`} data-testid="follow-detail">
          {detail}
        </span>
      )}
      {idle !== null && (
        <span
          className={`${tile.pictureBadge} ${styles.followChip}`}
          title={t('liveFollow.statusHint')}
          data-testid="follow-status"
        >
          {idle}
        </span>
      )}
      {stuck && <ZonesPausedChip away={away} />}
      {following && follow?.following === true && (
        <Button
          variant="primary"
          busy={follow.stopping}
          title={t('liveFollow.stopHint')}
          onClick={follow.stop}
        >
          {t('liveFollow.stop')}
        </Button>
      )}
      {follow !== undefined && !following && endText !== null && (
        <p
          className={`${styles.ptzNotice} ${styles.followEnd}`}
          aria-hidden="true"
          data-testid="follow-end"
        >
          {endText}
        </p>
      )}
      {/* Kept while the view is, so that the end is read out once when it comes. */}
      {follow !== undefined && <Status className="sr-only">{following ? null : endText}</Status>}
    </div>
  );
}
