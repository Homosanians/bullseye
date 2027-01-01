import { useCallback, useRef, useState } from 'react';
import { useAutoSave } from './settings/useAutoSave';

export interface SelfSavingText {
  /** What the field shows: what is being typed, else what is on its way, else what is stored. */
  text: string;
  /** The last save's refusal, until the field is typed in again; null for none. */
  failure: unknown;
  type: (text: string) => void;
  /** The field is left, or Enter: sends what was typed. True while anything is on its way. */
  commit: () => boolean;
  /** Escape: what was typed goes, and its refusal with it. */
  revert: () => void;
}

export interface SelfSavingTextOptions {
  /** The stored text when the field first shows. From then on the field knows it by the answers. */
  stored: string;
  /** Saves the text and answers with what is stored now. */
  save: (text: string) => Promise<string>;
  /** The text as it is sent. */
  clean?: (typed: string) => string;
  /** What a refusal does: the stored text comes back into the field, or the typing stays there. */
  refused?: 'back' | 'keep';
  /** All that was typed is stored. */
  onSaved?: () => void;
}

const asTyped = (text: string) => text;

/**
 * A text that saves itself as its field is left (`useAutoSave` for a field that is typed in). One
 * save goes after the other, in the order the field was left, and the field shows what is stored, or
 * what is still to be stored and is then sent. An answer never touches what is being typed.
 */
export function useSelfSavingText({
  stored,
  save,
  clean = asTyped,
  refused = 'back',
  onSaved,
}: SelfSavingTextOptions): SelfSavingText {
  const [typed, setTyped] = useState<string | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  const typing = useRef<string | null>(null);
  const kept = useRef(stored);
  // What the server has once all that was sent is answered: leaving the field is compared with it.
  const last = useRef(stored);
  const waiting = useRef(0);

  const hold = useCallback((text: string | null) => {
    typing.current = text;
    setTyped(text);
  }, []);

  const send = useCallback(
    async (next: string) => {
      kept.current = await save(next);
      return kept.current;
    },
    [save],
  );
  const { value, change } = useAutoSave(send, {
    onSaved: () => {
      waiting.current -= 1;
      if (waiting.current > 0) return;
      last.current = kept.current;
      if (typing.current === null) onSaved?.();
    },
    onFailed: (_, error) => {
      waiting.current -= 1;
      // One sent after it says what becomes of the field.
      if (waiting.current > 0) return;
      const sent = last.current;
      last.current = kept.current;
      if (typing.current !== null) return;
      setFailure(error);
      if (refused === 'keep') hold(sent);
    },
  });

  return {
    text: typed ?? value ?? stored,
    failure,
    type: (text) => {
      hold(text);
      setFailure(null);
    },
    commit: () => {
      if (typing.current !== null) {
        const next = clean(typing.current);
        hold(null);
        setFailure(null);
        if (next !== last.current) {
          last.current = next;
          waiting.current += 1;
          change(next, '');
        }
      }
      return waiting.current > 0;
    },
    revert: () => {
      hold(null);
      setFailure(null);
    },
  };
}
