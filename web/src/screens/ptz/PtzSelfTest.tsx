import { Check, X } from 'lucide-react';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import { PROBLEM_FORBIDDEN, type PtzCapabilities, type PtzSelfTest } from '../../api/types';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Modal, ModalActions } from '../../components/Modal';
import { describeError } from '../errors';
import styles from './ptz.module.css';

/** What the test looks at, in the order it asks, with the key of the reason the box gives when it did not pass. */
type CheckKey =
  | 'canMove'
  | 'canReportPosition'
  | 'canAbsolute'
  | 'canSavePreset'
  | 'canRemovePreset'
  | 'canMoveDiagonally'
  | 'homeWorks';

/** `no`: the words for a check that did not pass, where that takes nothing away ("not offered" otherwise). */
export const PTZ_CHECKS: readonly { key: CheckKey; label: string; no?: string }[] = [
  { key: 'canMove', label: 'Moves when told to' },
  // The Dahua moves left or right, or up or down, never both at once. Moving is still offered: Bullseye takes one axis after the other.
  { key: 'canMoveDiagonally', label: 'Moves diagonally', no: 'one axis at a time' },
  { key: 'canReportPosition', label: 'Says where it points' },
  { key: 'canAbsolute', label: 'Goes to a position' },
  { key: 'canSavePreset', label: 'Saves presets' },
  { key: 'canRemovePreset', label: 'Removes presets' },
  { key: 'homeWorks', label: 'Goes home' },
];

/** The consent the test needs: it moves the camera and writes to it. */
export const SELF_TEST_CONSENT =
  'The test moves the camera, and saves a test preset on it to check that presets work. It takes about ten seconds, up to a minute on a slow camera, and the camera is put back where it was. If the camera cannot remove a preset, one test preset stays on it.';

/** The record of what the camera did, as a list of passes and fails with the reason for each fail. */
export function PtzCapabilityList({ caps }: { caps: PtzCapabilities }) {
  const { t } = useTranslation('core');
  if (!caps.tested) {
    return (
      <p className={styles.ptzHint}>
        Not tested yet. Only moving and the camera’s own presets are offered.
      </p>
    );
  }
  return (
    <ul className={styles.ptzChecks}>
      {PTZ_CHECKS.map((check) => {
        // A record from an older box has no diagonal check: diagonal is what it always sent.
        const passed = caps[check.key] ?? true;
        const reason = caps.reasons[check.key];
        // Never "did not move" where nothing could be seen (2026-11-15), and never "passed" either (2026-12-08). Diagonal is tried
        // only on a camera seen to move: on any other it was not checked, whatever the record's default says.
        const unchecked =
          (check.key === 'canMove' && caps.moveUnchecked === true) ||
          (check.key === 'canMoveDiagonally' && !caps.canMove);
        const ticked = passed && !unchecked;
        return (
          <li key={check.key} className={styles.ptzCheck} data-passed={ticked ? '' : undefined}>
            <Icon icon={ticked ? Check : X} size="sm" />
            <span>
              {check.label}:{' '}
              <strong>
                {unchecked
                  ? t('ptzSteps.notChecked')
                  : passed
                    ? 'passed'
                    : (check.no ?? 'not offered')}
              </strong>
              {reason && (!passed || unchecked || check.key === 'canMove') ? (
                <span className={styles.ptzReason}> {reason}</span>
              ) : null}
            </span>
          </li>
        );
      })}
    </ul>
  );
}

type Phase =
  | { name: 'consent' }
  | { name: 'running' }
  | { name: 'done'; result: PtzSelfTest }
  | { name: 'failed'; text: string };

/**
 * Asks, runs and shows the PTZ self-test of a camera. It states what the test does to the camera before it runs
 * anything. Only an admin may run it: the box says so for anyone else.
 */
export function PtzSelfTestDialog({
  deviceId,
  onClose,
  onDone,
}: {
  deviceId: string;
  onClose: () => void;
  /** The test ran: the capabilities now. */
  onDone: (result: PtzSelfTest) => void;
}) {
  const api = useApi();
  const [phase, setPhase] = useState<Phase>({ name: 'consent' });

  useEffect(() => {
    if (phase.name !== 'running') return;
    let current = true;
    api.testPtz(deviceId, true).then(
      (result) => {
        if (!current) return;
        setPhase({ name: 'done', result });
        onDone(result);
      },
      (error: unknown) => {
        if (!current) return;
        if (error instanceof ApiError && error.problem.type === PROBLEM_FORBIDDEN) {
          setPhase({ name: 'failed', text: 'Only an admin can run the PTZ self-test.' });
          return;
        }
        const text = describeError(error);
        setPhase({
          name: 'failed',
          text: text.detail ? `${text.title}. ${text.detail}` : text.title,
        });
      },
    );
    return () => {
      current = false;
    };
    // `onDone` is the caller's; the test runs once per phase change.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [phase.name, api, deviceId]);

  // While it runs the consent stays, its Run button busy past --motion-busy-delay (README rule 24):
  // no "Testing the camera…" line; the result follows in its place.
  if (phase.name === 'consent' || phase.name === 'running') {
    const running = phase.name === 'running';
    return (
      <Modal title="Run PTZ self-test" onClose={running ? () => undefined : onClose} compact>
        <p className={styles.ptzConsent}>{SELF_TEST_CONSENT}</p>
        <ModalActions>
          <Button block onClick={onClose} disabled={running}>
            Cancel
          </Button>
          <Button
            block
            variant="primary"
            waiting={running}
            onClick={() => {
              setPhase({ name: 'running' });
            }}
          >
            Run the test
          </Button>
        </ModalActions>
      </Modal>
    );
  }
  if (phase.name === 'failed') {
    return (
      <Modal title="PTZ self-test" onClose={onClose} compact>
        <p role="alert" className={styles.ptzDialogError}>
          {phase.text}
        </p>
        <ModalActions>
          <Button block variant="primary" onClick={onClose}>
            Done
          </Button>
        </ModalActions>
      </Modal>
    );
  }
  const { capabilities, notes } = phase.result;
  return (
    <Modal title="PTZ self-test result" onClose={onClose} compact>
      <PtzCapabilityList caps={capabilities} />
      {capabilities.leftoverTestPreset !== null && (
        <p className={styles.ptzHint}>
          The camera would not remove the test preset (token {capabilities.leftoverTestPreset}). It
          stays on the camera.
        </p>
      )}
      {notes.length > 0 && (
        <ul className={styles.ptzNotes}>
          {notes.map((note) => (
            <li key={note}>{note}</li>
          ))}
        </ul>
      )}
      <ModalActions>
        <Button block variant="primary" onClick={onClose}>
          Done
        </Button>
      </ModalActions>
    </Modal>
  );
}
