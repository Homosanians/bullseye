import { useRef } from 'react';
import type { CameraCertificate } from '../api/types';
import { CopyButton } from '../components/CopyButton';
import { formatDay } from './format';
import adoptStyles from './adopt.module.css';

/** "3F:1A:9C:…", in lines of eight pairs, as browsers show a fingerprint. */
export function fingerprintLines(sha256: string): string[] {
  const pairs = sha256.match(/.{1,2}/g) ?? [];
  const lines: string[] = [];
  for (let at = 0; at < pairs.length; at += 8) lines.push(pairs.slice(at, at + 8).join(':'));
  return lines;
}

const day = formatDay;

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

  return (
    <dl className={`${adoptStyles.certificate} ${adoptStyles.textSm}`}>
      <dt className={adoptStyles.certificateWide}>{label}</dt>
      <dd className={`${adoptStyles.certificateWide} ${adoptStyles.fingerprintRow}`}>
        <span
          ref={text}
          className={adoptStyles.fingerprint}
          role="img"
          aria-label={`${label}: ${whole}`}
        >
          {lines.map((line) => (
            <span key={line} className={adoptStyles.fingerprintLine} aria-hidden="true">
              {line}
            </span>
          ))}
        </span>
        <CopyButton
          icon
          variant="text"
          text={whole}
          target={text}
          aria-label={`Copy ${label}`}
          className={adoptStyles.fingerprintCopy}
        />
      </dd>
      <dt>Subject</dt>
      <dd>{certificate.subject === '' ? 'None given' : certificate.subject}</dd>
      <dt>Valid</dt>
      <dd className={adoptStyles.certificateDays}>
        {day(certificate.notBefore)} – {day(certificate.notAfter)}
      </dd>
    </dl>
  );
}
