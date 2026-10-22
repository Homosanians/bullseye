import { Copy } from 'lucide-react';
import type { CameraCertificate } from '../api/types';
import { Icon } from '../components/Icon';
import styles from './screens.module.css';

/** "3F:1A:9C:…", in lines of eight pairs, as browsers show a fingerprint. */
export function fingerprintLines(sha256: string): string[] {
  const pairs = sha256.match(/.{1,2}/g) ?? [];
  const lines: string[] = [];
  for (let at = 0; at < pairs.length; at += 8) lines.push(pairs.slice(at, at + 8).join(':'));
  return lines;
}

// The UI is English only for now, so a day does not follow the browser's locale yet.
const dayFormat = new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeZone: 'UTC' });

/** A day as the app writes it: 28 May 2026. */
const day = (iso: string) => dayFormat.format(new Date(iso));

/** Puts text on the clipboard where the browser allows it; a refusal changes nothing. */
function copyText(text: string) {
  navigator.clipboard.writeText(text).catch(() => undefined);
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
  return (
    <dl className={`${styles.certificate} ${styles.textSm}`}>
      <dt className={styles.certificateWide}>{label}</dt>
      <dd className={`${styles.certificateWide} ${styles.fingerprintRow}`}>
        <span className={styles.fingerprint} role="img" aria-label={`${label}: ${whole}`}>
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
          onClick={() => {
            copyText(whole);
          }}
        >
          <Icon icon={Copy} />
        </button>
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
