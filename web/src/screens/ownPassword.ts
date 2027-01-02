import { useMemo, useRef, useState } from 'react';

/** What became of a password change whose form was closed before the answer. */
export type LatePasswordAnswer =
  { kind: 'changed' } | { kind: 'notChanged'; reason: string | null } | { kind: 'unknown' };

/**
 * The changes of the signed-in user's own password that this page sent, and what is still to be said
 * of them. Cancel does not stop one, so several can be on their way at once and answer in any order.
 */
export interface OwnPassword {
  /** What the page says, until it is dismissed or the form is opened again. */
  late: LatePasswordAnswer | null;
  forget: () => void;
  /** An attempt is sent. Call what it returns with its answer, and whether its form was closed by then. */
  sent: () => (answer: LatePasswordAnswer, closed: boolean) => void;
}

export function useOwnPassword(): OwnPassword {
  const [late, setLate] = useState<LatePasswordAnswer | null>(null);
  const attempts = useRef({
    /** How many were sent: each one's number. */
    sent: 0,
    /** The last one sent before a change was known to have gone through: what those before it answer is settled by that. */
    settled: 0,
    /** The newest one that was refused. */
    refused: 0,
    /** One ended with no answer that says what it did, and none has gone through since. */
    unsure: false,
  });
  return useMemo(
    () => ({
      late,
      forget: () => {
        setLate(null);
      },
      sent: () => {
        const all = attempts.current;
        all.sent += 1;
        const mine = all.sent;
        return (answer, closed) => {
          if (mine <= all.settled) return;
          if (answer.kind === 'changed') {
            all.settled = all.sent;
            all.unsure = false;
            setLate(closed ? answer : null);
          } else if (answer.kind === 'unknown' || all.unsure) {
            // A refusal may be for the very reason that the unsure one went through.
            all.unsure = true;
            if (closed) setLate({ kind: 'unknown' });
          } else if (mine > all.refused) {
            all.refused = mine;
            setLate(closed ? answer : null);
          }
        };
      },
    }),
    [late],
  );
}
