import { Copy } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import type { CameraCertificate } from '../api/types';
import { Icon } from '../components/Icon';
import { Status } from '../components/Status';
import { formatDay } from './format';
import styles from './screens.module.css';

/** "3F:1A:9C:…", in lines of eight pairs, as browsers show a fingerprint. */
export function fingerprintLines(sha256: string): string[] {
  const pairs = sha256.match(/.{1,2}/g) ?? [];
  const lines: string[] = [];
  for (let at = 0; at < pairs.length; at += 8) lines.push(pairs.slice(at, at + 8).join(':'));
  return lines;
}

const day = formatDay;

/** How long the answer of the Copy button stays. */
const FEEDBACK_MS = 2000;

/** True when the text went to the clipboard. A page on plain HTTP has no clipboard at all. */
async function copyText(text: string): Promise<boolean> {
  try {
    // eslint-disable-next-line @typescript-eslint/no-unnecessary-condition
    if (!navigator.clipboard?.writeText) return false;
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}

/**
 * A camera's HTTPS certificate as the box saw it: the SHA-256 fingerprint, grouped
 * in lines of eight pairs that never break inside a pair, then its subject and the days it is
 * valid between. What a person compares with the fingerprint the camera's own web page or label
 * shows.
 */
export function CertificateFacts({
  certificate,
  label = 'SHA-256 fingerprint',
}: {
  certificate: CameraCertificate;
  label?: string;
}) {
  const lines = fingerprintLines(certificate.sha256);
  const whole = lines.join(':');
  const text = useRef<HTMLSpanElement>(null);
  const [feedback, setFeedback] = useState<string | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  useEffect(
    () => () => {
      if (timer.current !== null) clearTimeout(timer.current);
    },
    [],
  );

  function copy() {
    void copyText(whole).then((copied) => {
      if (!copied && text.current) {
        // No clipboard: the fingerprint is selected, so that Ctrl+C copies it.
        const range = document.createRange();
        range.selectNodeContents(text.current);
        const selection = window.getSelection();
        selection?.removeAllRanges();
        selection?.addRange(range);
      }
      setFeedback(copied ? 'Copied' : 'Copy failed — select and copy');
      if (timer.current !== null) clearTimeout(timer.current);
      timer.current = setTimeout(() => {
        setFeedback(null);
      }, FEEDBACK_MS);
    });
  }

  return (
    <dl className={`${styles.certificate} ${styles.textSm}`}>
      <dt className={styles.certificateWide}>{label}</dt>
      <dd className={`${styles.certificateWide} ${styles.fingerprintRow}`}>
        <span
          ref={text}
          className={styles.fingerprint}
          role="img"
          aria-label={`${label}: ${whole}`}
        >
          {lines.map((line) => (
            <span key={line} className={styles.fingerprintLine} aria-hidden="true">
              {line}
            </span>
          ))}
        </span>
        <button
          type="button"
          className={styles.copyButton}
          aria-label={`Copy ${label}`}
          title="Copy"
          onClick={copy}
        >
          <Icon icon={Copy} />
        </button>
      </dd>
      <dd className={styles.certificateWide}>
        <Status className={styles.copyNote}>{feedback}</Status>
      </dd>
      <dt>Subject</dt>
      <dd>{certificate.subject === '' ? 'None given' : certificate.subject}</dd>
      <dt>Valid</dt>
      <dd className={styles.certificateDays}>
        {day(certificate.notBefore)} – {day(certificate.notAfter)}
      </dd>
    </dl>
  );
}
