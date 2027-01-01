import { useState } from 'react';
import { describeError } from '../errors';
import { useSelfSavingText } from '../useSelfSavingText';
import addToCaseStyles from './addToCase.module.css';
import styles from './cases.module.css';

export interface SavedTextProps {
  /** Names the field for assistive technology. */
  label: string;
  /** The saved text when the field first shows. Later changes of it do not touch what is typed. */
  value: string;
  placeholder?: string;
  /** A line (`input`), the clip note and the title, or a text area. */
  kind?: 'line' | 'area';
  /** An empty text is refused here without a call (the title). */
  required?: boolean;
  maxLength?: number;
  className?: string;
  /** Saves the text; a rejection is said under the field and the typing stays. */
  onSave: (text: string) => Promise<void>;
}

/**
 * A text saved when the field loses focus. What is typed lives here, not in the page: a save that
 * lands, or the page's data being replaced after another save, never overwrites what the person
 * is typing, and a failed save keeps it. Escape puts back the last saved text.
 */
export function SavedText({
  label,
  value,
  placeholder,
  kind = 'line',
  required = false,
  maxLength,
  className,
  onSave,
}: SavedTextProps) {
  const text = useSelfSavingText({
    stored: value,
    save: async (next) => {
      await onSave(next);
      return next;
    },
    refused: 'keep',
  });
  const [empty, setEmpty] = useState(false);
  const failure = empty
    ? 'This cannot be empty.'
    : text.failure === null
      ? null
      : describeError(text.failure).title;
  const type = (next: string) => {
    text.type(next);
    setEmpty(false);
  };
  const save = () => {
    if (required && text.text.trim() === '') setEmpty(true);
    else text.commit();
  };

  const common = {
    'aria-label': label,
    'aria-invalid': failure === null ? undefined : true,
    placeholder,
    maxLength,
    value: text.text,
    className,
    onBlur: save,
  };

  return (
    <div className={styles.savedText}>
      {kind === 'area' ? (
        <textarea
          {...common}
          rows={5}
          onChange={(event) => {
            type(event.target.value);
          }}
        />
      ) : (
        <input
          {...common}
          type="text"
          onChange={(event) => {
            type(event.target.value);
          }}
          onKeyDown={(event) => {
            if (event.key === 'Enter') event.currentTarget.blur();
            if (event.key === 'Escape') {
              text.revert();
              setEmpty(false);
            }
          }}
        />
      )}
      {failure && (
        <p role="alert" className={addToCaseStyles.fieldError}>
          {failure}
        </p>
      )}
    </div>
  );
}
