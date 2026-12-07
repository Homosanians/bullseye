import type { TFunction } from 'i18next';

/*
 * The words of an analysis replay's codes (the box sends codes, the web words them,
 * `analysisReplay` in the core catalog). A code this build does not know reads as "Other", never
 * as itself. Each case is a literal key, so the catalog checks see every word used.
 */

/** A stage's name. */
export function stageWords(t: TFunction, stage: string): string {
  switch (stage) {
    case 'decode':
      return t('analysisReplay.stage.decode');
    case 'motion':
      return t('analysisReplay.stage.motion');
    case 'gate':
      return t('analysisReplay.stage.gate');
    case 'detector':
      return t('analysisReplay.stage.detector');
    case 'filter':
      return t('analysisReplay.stage.filter');
    case 'tracker':
      return t('analysisReplay.stage.tracker');
    case 'weak_tracker':
      return t('analysisReplay.stage.weakTracker');
    case 'track':
      return t('analysisReplay.stage.track');
    case 'zone':
      return t('analysisReplay.stage.zone');
    case 'gap':
      return t('analysisReplay.stage.gap');
    default:
      return t('analysisReplay.other');
  }
}

function decodeWords(t: TFunction, code: string): string | null {
  if (code === 'decoded') return t('analysisReplay.decode.decoded');
  if (code === 'skipped') return t('analysisReplay.decode.skipped');
  return null;
}

function motionWords(t: TFunction, code: string): string | null {
  if (code === 'active') return t('analysisReplay.motion.active');
  if (code === 'settling') return t('analysisReplay.motion.settling');
  if (code === 'quiet') return t('analysisReplay.motion.quiet');
  return null;
}

function gateWords(t: TFunction, code: string): string | null {
  switch (code) {
    case 'always':
      return t('analysisReplay.gate.always');
    case 'motion':
      return t('analysisReplay.gate.motion');
    case 'trigger':
      return t('analysisReplay.gate.trigger');
    case 'ptz':
      return t('analysisReplay.gate.ptz');
    case 'floor':
      return t('analysisReplay.gate.floor');
    case 'motion_lookback':
      return t('analysisReplay.gate.motionLookback');
    case 'rate':
      return t('analysisReplay.gate.rate');
    case 'asleep':
      return t('analysisReplay.gate.asleep');
    default:
      return null;
  }
}

function detectorWords(t: TFunction, code: string): string | null {
  return code === 'detected' ? t('analysisReplay.detector.detected') : null;
}

function dropWords(t: TFunction, code: string): string | null {
  if (code === 'label_not_looked_for') return t('analysisReplay.drop.labelNotLookedFor');
  if (code === 'too_small') return t('analysisReplay.drop.tooSmall');
  if (code === 'stationary') return t('analysisReplay.drop.stationary');
  return null;
}

function associationWords(t: TFunction, code: string): string | null {
  switch (code) {
    case 'matched_high':
      return t('analysisReplay.association.matchedHigh');
    case 'matched_low':
      return t('analysisReplay.association.matchedLow');
    case 'started':
      return t('analysisReplay.association.started');
    case 'under_new_track':
      return t('analysisReplay.association.underNewTrack');
    case 'unmatched_low':
      return t('analysisReplay.association.unmatchedLow');
    case 'below_floor':
      return t('analysisReplay.association.belowFloor');
    default:
      return null;
  }
}

function trackWords(t: TFunction, code: string): string | null {
  switch (code) {
    case 'confirmed':
      return t('analysisReplay.track.confirmed');
    case 'held':
      return t('analysisReplay.track.held');
    case 'reported':
      return t('analysisReplay.track.reported');
    case 'updated':
      return t('analysisReplay.track.updated');
    case 'ended':
      return t('analysisReplay.track.ended');
    case 'remembered':
      return t('analysisReplay.track.remembered');
    default:
      return null;
  }
}

function holdCodeWords(t: TFunction, code: string): string | null {
  switch (code) {
    case 'none':
      return t('analysisReplay.hold.none');
    case 'not_moved':
      return t('analysisReplay.hold.notMoved');
    case 'excluded':
      return t('analysisReplay.hold.excluded');
    case 'ptz_away':
      return t('analysisReplay.hold.ptzAway');
    case 'ended_by_ptz':
      return t('analysisReplay.hold.endedByPtz');
    case 'merged_into_live':
      return t('analysisReplay.hold.mergedIntoLive');
    case 'label_not_looked_for':
      return t('analysisReplay.hold.labelNotLookedFor');
    case 'relabelled':
      return t('analysisReplay.hold.relabelled');
    default:
      return null;
  }
}

function zoneWords(t: TFunction, code: string): string | null {
  if (code === 'entered') return t('analysisReplay.zone.entered');
  if (code === 'left') return t('analysisReplay.zone.left');
  return null;
}

function gapWords(t: TFunction, code: string): string | null {
  return code === 'no_footage' ? t('analysisReplay.gap.noFootage') : null;
}

type Family = (t: TFunction, code: string) => string | null;

/** Each stage's own words. */
const FAMILIES: Record<string, Family> = {
  decode: decodeWords,
  motion: motionWords,
  gate: gateWords,
  detector: detectorWords,
  filter: dropWords,
  tracker: associationWords,
  weak_tracker: associationWords,
  track: trackWords,
  zone: zoneWords,
  gap: gapWords,
};

/**
 * A record's code in words, by its stage's own words only (`motion` is a stage, a motion state and
 * a gate cause, each said differently). A code its stage does not know, or a stage this build does
 * not know, is "Other".
 */
export function codeWords(t: TFunction, stage: string, code: string): string {
  const own = Object.hasOwn(FAMILIES, stage) ? FAMILIES[stage]?.(t, code) : null;
  return own ?? t('analysisReplay.other');
}

/** How a replay ended: done, cancelled or failed. A done replay with a reason also says `partlyReadWords`. */
export function stateWords(t: TFunction, state: string): string {
  if (state === 'done') return t('analysisReplay.state.done');
  if (state === 'cancelled') return t('analysisReplay.state.cancelled');
  if (state === 'failed') return t('analysisReplay.state.failed');
  return t('analysisReplay.other');
}

/** The note of a done replay that read only part of its span; its reason goes beside it (`errorWords`). */
export function partlyReadWords(t: TFunction): string {
  return t('analysisReplay.note.partlyRead');
}

/** What held a track back or ended it, or "Other". */
export function holdWords(t: TFunction, hold: string): string {
  return holdCodeWords(t, hold) ?? t('analysisReplay.other');
}

/** The stream a replay read. */
export function streamWords(t: TFunction, stream: string): string {
  if (stream === 'sub') return t('analysisReplay.stream.sub');
  if (stream === 'main_scaled') return t('analysisReplay.stream.mainScaled');
  if (stream === 'main_full') return t('analysisReplay.stream.mainFull');
  // "Main stream at full size" asked, and the main stream was not recorded for the span.
  if (stream === 'none') return t('analysisReplay.refusal.mainNotRecorded');
  return t('analysisReplay.other');
}

/** A note of the 201 (`REPLAY_NOTES`) or of the web (`offset_unmeasured`); `size` is the decoded size, for `main_scaled`. */
export function noteWords(
  t: TFunction,
  note: string,
  size: { width: number; height: number } | null = null,
): string {
  switch (note) {
    case 'detection_off':
      return t('analysisReplay.note.detectionOff');
    case 'main_scaled':
      return size === null
        ? t('analysisReplay.stream.mainScaled')
        : t('analysisReplay.note.mainScaled', { width: size.width, height: size.height });
    case 'main_full_not_live':
      return t('analysisReplay.note.mainFullNotLive');
    case 'offset_unmeasured':
      return t('analysisReplay.note.offsetUnmeasured');
    case 'values_tried':
      return t('analysisReplay.note.valuesTried');
    case 'model_tried':
      return t('analysisReplay.note.modelTried');
    default:
      return t('analysisReplay.other');
  }
}

/** What a running replay waits for before its first footage, in words (`REPLAY_PHASES`). */
export function progressWords(
  t: TFunction,
  progress: { phase: string; model: string },
): string | null {
  switch (progress.phase) {
    case 'loading_model':
      return t('analysisReplay.panel.loadingModel', { model: progress.model });
    case 'waiting_detector':
      return t('analysisReplay.panel.waitingDetector');
    default:
      // `starting`: nothing to say beyond the waiting button.
      return null;
  }
}

/**
 * Why a replay did not start or did not finish: a refusal (`REPLAY_REFUSALS`) or the box's end
 * reason (`REPLAY_END_REASONS`).
 */
export function errorWords(
  t: TFunction,
  error: { reason: string; replayingUser?: string; maxSeconds?: number },
): string {
  switch (error.reason) {
    case 'replay_too_long':
      return t('analysisReplay.refusal.replayTooLong', { seconds: error.maxSeconds ?? 0 });
    case 'replay_busy':
      // Only another user's replay is named; with no name (Bullseye's own replay still ending) it is
      // never a name-less " is replaying now".
      return error.replayingUser
        ? t('analysisReplay.refusal.replayBusy', { user: error.replayingUser })
        : t('analysisReplay.end.busy');
    case 'ai_unavailable':
    case 'not_started':
      return t('analysisReplay.refusal.aiUnavailable');
    case 'no_recording':
      return t('analysisReplay.refusal.noRecording');
    case 'validation':
      return t('analysisReplay.refusal.validation');
    case 'forbidden':
      return t('analysisReplay.refusal.forbidden');
    case 'network':
      return t('analysisReplay.refusal.network');
    case 'gone':
      return t('analysisReplay.end.gone');
    case 'start_gone':
      return t('analysisReplay.end.startGone');
    case 'not_written':
      return t('analysisReplay.end.notWritten');
    case 'not_allowed':
      return t('analysisReplay.end.notAllowed');
    case 'read_busy':
      return t('analysisReplay.end.readBusy');
    case 'none':
      return t('analysisReplay.refusal.mainNotRecorded');
    case 'busy':
      return t('analysisReplay.end.busy');
    case 'decoder':
      return t('analysisReplay.end.decoder');
    case 'unavailable':
      return t('analysisReplay.end.unavailable');
    case 'connection':
      return t('analysisReplay.end.connection');
    case 'pipeline':
      return t('analysisReplay.end.pipeline');
    case 'model':
      return t('analysisReplay.end.model');
    case 'unknown':
      return t('analysisReplay.refusal.unknown');
    default:
      return t('analysisReplay.end.unknown');
  }
}
