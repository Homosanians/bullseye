import { useRef } from 'react';
import { COPY_WORDS, CopyFace, useCopy } from './CopyButton';
import { Status } from './Status';
import styles from './NameChip.module.css';

/**
 * A person's name inside a sentence, as inline code is in a document: a rounded chip a step above
 * its surface, in the sentence's own size. A press copies the name with the
 * copy button's feedback: a
 * check and "Copied" in the chip for a moment, said by a polite live region. The chip's name is
 * the person's name, so a sentence or a heading around it still reads whole.
 */
export function NameChip({ name }: { name: string }) {
  const text = useRef<HTMLSpanElement>(null);
  const { result, copy } = useCopy(name, text);
  return (
    <>
      <button
        type="button"
        className={styles.nameChip}
        data-name-chip=""
        title={result === 'select' ? COPY_WORDS.select : 'Copy'}
        onClick={() => void copy()}
      >
        <CopyFace result={result}>
          <span ref={text} className={styles.nameChipText}>
            {name}
          </span>
        </CopyFace>
      </button>
      <Status as="span" className="sr-only">
        {result === null ? null : COPY_WORDS[result]}
      </Status>
    </>
  );
}
