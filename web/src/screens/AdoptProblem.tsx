import type { Ref } from 'react';
import type { ErrorMessage } from './errors';
import styles from './AdoptProblem.module.css';

/**
 * Words for the check a profile failed, by the reason the server names. A reason this app does not
 * know is shown as the server sent it, so a newer server never shows a blank.
 */
const REASONS: Record<string, string> = {
  NotRecordableCodec: 'Video format is not H.264 or H.265',
  StreamUriRefused: 'The camera refused to give the stream address',
  StreamUriUnreadable: 'The stream address could not be read',
  NotRtsp: 'The stream address is not an RTSP address',
  LoginInAddress: 'The login is in the stream address where it cannot be taken out',
  OtherLogin: 'The stream address carries another login than the other streams',
};

export const reasonWords = (reason: string): string => REASONS[reason] ?? reason;

/**
 * A failure of adding a camera, with its explanation and, when the camera answered but nothing
 * could be used, a "Details" disclosure of every profile that was left out and the check it failed.
 * The same alert as the wizard's other failures, so the window can show it in their place:
 * `<AdoptProblem message={…} />` where it shows `<Problem message={…} />` for the start of an adoption.
 */
export function AdoptProblem({
  id,
  message,
  ref,
}: {
  id?: string;
  message: ErrorMessage;
  /** For a step that moves the focus to the explanation. */
  ref?: Ref<HTMLDivElement>;
}) {
  const profiles = message.profiles ?? [];
  return (
    <div id={id} ref={ref} tabIndex={ref ? -1 : undefined} role="alert" className={styles.alert}>
      <strong>{message.title}</strong>
      {message.detail && <div>{message.detail}</div>}
      {message.hints && message.hints.length > 0 && (
        <ul>
          {message.hints.map((hint) => (
            <li key={hint}>{hint}</li>
          ))}
        </ul>
      )}
      {profiles.length > 0 && (
        <details className={styles.details}>
          <summary>Details</summary>
          <p>
            What the server found in each stream the camera listed. It holds no address, host, user
            name or password, so it is safe to send to us.
          </p>
          <ul aria-label="Streams left out">
            {profiles.map((profile) => (
              <li key={profile.token}>
                <strong>{profile.token}</strong>: {reasonWords(profile.reason)}
                <div className={styles.check}>{profile.detail}</div>
              </li>
            ))}
          </ul>
        </details>
      )}
    </div>
  );
}
