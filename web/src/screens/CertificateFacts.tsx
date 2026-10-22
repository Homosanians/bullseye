import type { CameraCertificate } from '../api/types';
import styles from './screens.module.css';

/** "3F:1A:9C:…", in lines of eight pairs, as browsers show a fingerprint. */
export function fingerprintLines(sha256: string): string[] {
  const pairs = sha256.match(/.{1,2}/g) ?? [];
  const lines: string[] = [];
  for (let at = 0; at < pairs.length; at += 8) lines.push(pairs.slice(at, at + 8).join(':'));
  return lines;
}

/** A day as read anywhere: 2026-01-01. */
const day = (iso: string) => new Date(iso).toISOString().slice(0, 10);

/**
 * A camera's HTTPS certificate as the box saw it: the SHA-256 fingerprint, grouped,
 * then its subject and the days it is valid between. What a person compares with the fingerprint
 * the camera's own web page or label shows.
 */
export function CertificateFacts({
  certificate,
  label = 'SHA-256 fingerprint',
}: {
  certificate: CameraCertificate;
  label?: string;
}) {
  const lines = fingerprintLines(certificate.sha256);
  return (
    <dl className={`${styles.certificate} ${styles.textSm}`}>
      <dt>{label}</dt>
      <dd className={styles.fingerprint} aria-label={`${label}: ${lines.join(':')}`}>
        {lines.map((line) => (
          <span key={line} aria-hidden="true">
            {line}
          </span>
        ))}
      </dd>
      <dt>Subject</dt>
      <dd>{certificate.subject === '' ? 'None given' : certificate.subject}</dd>
      <dt>Valid</dt>
      <dd>
        {day(certificate.notBefore)} to {day(certificate.notAfter)}
      </dd>
    </dl>
  );
}
