import { useMemo, useRef, useState } from 'react';

/** What became of a change of the signed-in user's own password. `unknown`: no answer, or none that says what it did. */
export type LatePasswordAnswer =
  { kind: 'changed' } | { kind: 'notChanged'; reason: string | null } | { kind: 'unknown' };

export type End = 'changed' | 'refused' | 'unknown';

/**
 * One change that was sent, kept until all it can say has been said. Cancel does not stop one, so several
 * can be on their way at once and be answered in any order.
 */
export interface Attempt {
  id: number;
  /** `null` while it is not answered. */
  answer: LatePasswordAnswer | null;
  /** Its end is unknown, and the person has been told so. */
  said?: true;
  /** It was on its way as a success was said: only a success of its own is still news. */
  overtaken?: true;
}

type Attempts = readonly Attempt[];

/**
 * The one message of the page, always worked out from the attempts, never kept. Nothing while the form
 * is open: the page is behind it, and what came meanwhile is said once it closes. A success wins over
 * all else. "Not changed" is said only when no attempt can still have changed it.
 */
export function messageOf(attempts: Attempts, formOpen: boolean): LatePasswordAnswer | null {
  if (formOpen) return null;
  const answers = attempts.map((one) => one.answer);
  const changed = answers.find((answer) => answer?.kind === 'changed');
  if (changed) return changed;
  const news = attempts.some((one) => one.answer !== null && one.said !== true);
  if (!news) return null;
  if (answers.some((answer) => answer === null || answer.kind === 'unknown')) {
    return { kind: 'unknown' };
  }
  return answers.at(-1) ?? null;
}

export function sent(attempts: Attempts, id: number): Attempts {
  return [...attempts, { id, answer: null }];
}

/** A success was said: what had ended is settled by it, and so is a refusal still to come. */
function settled(attempts: Attempts): Attempts {
  return attempts
    .filter((one) => one.answer === null)
    .map((one): Attempt => ({ ...one, overtaken: true }));
}

/** An attempt is answered; `inForm`: the form it was sent from is still open, and shows it. */
export function answered(
  attempts: Attempts,
  id: number,
  answer: LatePasswordAnswer,
  inForm: boolean,
): Attempts {
  const attempt = attempts.find((one) => one.id === id);
  if (attempt === undefined) return attempts;
  const others = attempts.filter((one) => one !== attempt);
  if (answer.kind === 'changed' && inForm) return settled(others);
  if (answer.kind !== 'changed' && attempt.overtaken) return others;
  if (answer.kind === 'notChanged' && inForm) return others;
  return attempts.map((one) => (one === attempt ? { ...one, answer } : one));
}

/**
 * The message is dismissed, or the form is opened again: what it said is settled. An unknown end stays
 * one, so that the next refusal is not taken for "not changed".
 */
export function forgotten(attempts: Attempts): Attempts {
  if (attempts.some((one) => one.answer?.kind === 'changed')) return settled(attempts);
  return attempts
    .filter((one) => one.answer?.kind !== 'notChanged')
    .map((one): Attempt => (one.answer === null ? one : { ...one, said: true }));
}

/** The changes of their own password this page sent, for the form that sends them and the page that says what came of them. */
export interface OwnPassword {
  /** What the page says now. */
  late: LatePasswordAnswer | null;
  forget: () => void;
  /** The form is on the screen. Call what it returns once it is gone. */
  formOpened: () => () => void;
  /** An attempt is sent. Call what it returns with its answer, and whether its form is still open. */
  send: () => (answer: LatePasswordAnswer, inForm: boolean) => void;
}

export function useOwnPassword(): OwnPassword {
  const [attempts, setAttempts] = useState<Attempts>([]);
  const [formOpen, setFormOpen] = useState(false);
  const lastId = useRef(0);
  // The same functions for good: the form's effect runs once for each form.
  const acts = useMemo(
    () => ({
      forget: () => {
        setAttempts(forgotten);
      },
      formOpened: () => {
        setAttempts(forgotten);
        setFormOpen(true);
        return () => {
          setFormOpen(false);
        };
      },
      send: () => {
        lastId.current += 1;
        const id = lastId.current;
        setAttempts((was) => sent(was, id));
        return (answer: LatePasswordAnswer, inForm: boolean) => {
          setAttempts((was) => answered(was, id, answer, inForm));
        };
      },
    }),
    [],
  );
  return { late: messageOf(attempts, formOpen), ...acts };
}
