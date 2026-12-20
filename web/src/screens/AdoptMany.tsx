import { Cctv, Eye, EyeOff } from 'lucide-react';
import { useCallback, useEffect, useRef, useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../api/context';
import type { CameraCertificate, Device, DiscoveredCamera, StreamTest } from '../api/types';
import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Group, Groups } from '../components/Grouping';
import { Icon } from '../components/Icon';
import { InfoTip } from '../components/InfoTip';
import { Modal, ModalActions } from '../components/Modal';
import { StatusText, type StatusWordTone } from '../components/ActionLinks';
import { Status } from '../components/Status';
import { TextInput } from '../components/TextInput';
import inputStyles from '../components/TextInput.module.css';
import { trustable } from './AdoptModal';
import { CertificateFacts } from './CertificateFacts';
import { MACHINE_TEXT } from './CameraLoginFields';
import { chooseNames } from './cameraName';
import { describeError, type ErrorMessage } from './errors';
import adoptStyles from './adopt.module.css';
import styles from './screens.module.css';

/** The most cameras adopted at the same time: the media core tests four at once at most. */
export const BATCH_CONCURRENCY = 3;

type RowStatus = 'waiting' | 'checking' | 'trust' | 'connecting' | 'adopted' | 'failed' | 'stopped';

interface Row {
  camera: DiscoveredCamera;
  status: RowStatus;
  failure: ErrorMessage | null;
  /** While `status` is `trust`: the certificate the box saw, and whether it is another than before. */
  certificate: CameraCertificate | null;
  changed: boolean;
  /** The user ticked this certificate to be trusted. */
  ticked: boolean;
  /** The certificate was trusted in this batch: the camera needs no check before its login. */
  trusted: boolean;
  device: Device | null;
  /** The name to store the camera under when it would otherwise share one; null to keep its own. */
  name: string | null;
}

const WORDS: Record<RowStatus, string> = {
  waiting: 'Waiting',
  checking: 'Checking…',
  trust: 'Certificate to trust',
  connecting: 'Connecting…',
  adopted: 'Adopted',
  failed: 'Failed',
  stopped: 'Stopped',
};

/** The tone of each status word: waiting is neutral, connecting is info, a certificate to trust warns. */
const TONES: Record<RowStatus, StatusWordTone> = {
  waiting: 'muted',
  checking: 'info',
  trust: 'warning',
  connecting: 'info',
  adopted: 'success',
  failed: 'danger',
  stopped: 'muted',
};

/** Reads a flag the compiler would otherwise take as unchanged across an await. */
const isSet = (flag: { current: boolean }) => flag.current;

const isBusy = (row: Row) =>
  row.status === 'waiting' || row.status === 'checking' || row.status === 'connecting';

/** What a test that did not pass says, as the single flow's test step does. */
function testFailure(test: StreamTest): ErrorMessage {
  const broken = test.streams.filter((stream) => !stream.connected || stream.problem !== null);
  const detail = broken
    .map(
      (stream) =>
        `${stream.role === 'main' ? 'Main' : 'Sub'}: ${stream.problem ?? 'The stream did not connect.'}`,
    )
    .join(' ');
  return {
    title: 'Recording cannot start yet',
    ...(detail === '' ? {} : { detail }),
  };
}

export { chooseNames };

const address = (camera: DiscoveredCamera) =>
  camera.port != null && camera.port !== 80
    ? `${camera.address}:${String(camera.port)}`
    : camera.address;

/**
 * Adopts several found cameras with one ONVIF login. Each camera goes through the
 * single-camera API, at most `BATCH_CONCURRENCY` at a time: start (the login), test, confirm,
 * with the streams the single flow chooses by itself. The login is read from its field once, is
 * held in memory only for as long as a camera still waits for it, and is dropped when the batch
 * has settled or the window goes.
 */
export function ManyStep({
  cameras,
  names: chosenNames,
  onClose,
  onAdopted,
  onOneByOne,
}: {
  cameras: DiscoveredCamera[];
  /** The name chosen for each camera, by id; a camera without one keeps the name it gave itself. */
  names?: Readonly<Record<string, string>>;
  onClose: () => void;
  /** Tells the page which devices exist now, each once. */
  onAdopted: (devices: Device[]) => void;
  /** Back to the list, to adopt the cameras that failed one at a time. */
  onOneByOne: (failed: DiscoveredCamera[]) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [rows, setRows] = useState<Row[]>(() =>
    cameras.map((camera) => ({
      camera,
      status: 'waiting',
      failure: null,
      certificate: null,
      changed: false,
      ticked: true,
      trusted: false,
      device: null,
      name: null,
    })),
  );
  const [phase, setPhase] = useState<'login' | 'run'>('login');
  const [asking, setAsking] = useState(false);
  const [revealed, setRevealed] = useState(false);
  const [username, setUsername] = useState('');
  const [hasPassword, setHasPassword] = useState(false);
  const passwordField = useRef<HTMLInputElement>(null);
  // The ids of the cameras the next run is for (all of them, then the failed ones).
  const [targets, setTargets] = useState<ReadonlySet<string>>(
    () => new Set(cameras.map((camera) => camera.id)),
  );

  const rowsRef = useRef(rows);
  const login = useRef<{ username: string; password: string } | null>(null);
  const active = useRef(0);
  const stopped = useRef(false);
  const pumpAgain = useRef<() => void>(() => undefined);
  const mounted = useRef(true);
  const reported = useRef(new Set<string>());

  const change = useCallback((id: string, patch: Partial<Row>) => {
    rowsRef.current = rowsRef.current.map((row) =>
      row.camera.id === id ? { ...row, ...patch } : row,
    );
    if (mounted.current) setRows(rowsRef.current);
  }, []);

  const report = useCallback(() => {
    const fresh = rowsRef.current
      .map((row) => row.device)
      .filter((device): device is Device => device !== null && !reported.current.has(device.id));
    if (fresh.length === 0) return;
    for (const device of fresh) reported.current.add(device.id);
    onAdopted(fresh);
  }, [onAdopted]);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      stopped.current = true;
      login.current = null;
    };
  }, []);

  // When nothing is left to do: the login is forgotten and the page is told of the devices.
  const settle = useCallback(() => {
    if (active.current > 0) return;
    const current = rowsRef.current;
    if (current.some(isBusy)) return;
    // A camera waiting for its certificate to be trusted still needs the login.
    if (!current.some((row) => row.status === 'trust')) login.current = null;
    report();
  }, [report]);

  const job = useCallback(
    async (id: string) => {
      const row = rowsRef.current.find((candidate) => candidate.camera.id === id);
      const credential = login.current;
      if (!row || !credential || stopped.current) {
        change(id, { status: 'stopped' });
        return;
      }
      const camera = row.camera;
      let adoptionId: string | null = null;
      try {
        // An HTTPS camera found by discovery: its certificate is looked at before any login goes.
        if (camera.secure === true && !camera.certificate && !row.trusted) {
          change(id, { status: 'checking' });
          await api.probeCamera(
            camera.port == null
              ? { address: camera.address }
              : { address: camera.address, port: camera.port },
          );
        }
        change(id, { status: 'connecting' });
        const adoption = await api.startAdoption({
          cameraId: camera.id,
          username: credential.username,
          password: credential.password,
        });
        adoptionId = adoption.id;
        if (isSet(stopped)) throw new Stopped();
        const test = await api.testAdoption(adoption.id);
        if (!test.passed) {
          change(id, { status: 'failed', failure: testFailure(test) });
          return;
        }
        if (isSet(stopped)) throw new Stopped();
        const device = await api.confirmAdoption(
          adoption.id,
          row.name === null ? undefined : { name: row.name },
        );
        adoptionId = null;
        change(id, { status: 'adopted', failure: null, device });
      } catch (error: unknown) {
        if (error instanceof Stopped) {
          change(id, { status: 'stopped' });
          return;
        }
        const certificate = trustable(error);
        if (certificate) {
          change(id, {
            status: 'trust',
            certificate: certificate.certificate,
            changed: certificate.changed === true,
            ticked: true,
            failure: null,
          });
        } else {
          change(id, { status: 'failed', failure: describeError(error) });
        }
      } finally {
        // An adoption that did not end in a device is not kept on the server.
        if (adoptionId !== null) api.cancelAdoption(adoptionId).catch(() => undefined);
      }
    },
    [api, change],
  );

  const pump = useCallback(() => {
    while (active.current < BATCH_CONCURRENCY && !stopped.current) {
      const next = rowsRef.current.find((row) => row.status === 'waiting');
      if (!next) break;
      // Taken at once, so that the next look does not take it again.
      change(next.camera.id, { status: 'checking' });
      active.current += 1;
      void job(next.camera.id).finally(() => {
        active.current -= 1;
        if (mounted.current) pumpAgain.current();
        settle();
      });
    }
    settle();
  }, [change, job, settle]);

  // A job that ends asks the newest `pump` for the next camera.
  useEffect(() => {
    pumpAgain.current = pump;
  }, [pump]);

  function start(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const password = passwordField.current?.value ?? '';
    if (username.trim() === '' || password === '') return;
    // The field is emptied now: the login lives in memory only, for this batch.
    if (passwordField.current) passwordField.current.value = '';
    setHasPassword(false);
    login.current = { username: username.trim(), password };
    rowsRef.current = rowsRef.current.map((row) =>
      targets.has(row.camera.id)
        ? { ...row, status: 'waiting', failure: null, certificate: null }
        : row,
    );
    setRows(rowsRef.current);
    setPhase('run');
    // The names were chosen, and checked against each other and the devices, before this step.
    rowsRef.current = rowsRef.current.map((row) => {
      const chosen = chosenNames?.[row.camera.id]?.trim();
      return { ...row, name: chosen === undefined || chosen === row.camera.name ? null : chosen };
    });
    setRows(rowsRef.current);
    pump();
  }

  // The user's answer to the certificates listed: the ticked ones are trusted, then wait for a slot.
  function trustListed() {
    const listed = rowsRef.current.filter((row) => row.status === 'trust');
    for (const row of listed) {
      if (!row.ticked || !row.certificate) {
        change(row.camera.id, {
          status: 'failed',
          failure: { title: 'The certificate was not trusted' },
        });
        continue;
      }
      const certificate = row.certificate;
      change(row.camera.id, { status: 'checking' });
      active.current += 1;
      api
        .trustCameraCertificate(row.camera.id, { sha256: certificate.sha256 })
        .then(
          () => {
            change(row.camera.id, { status: 'waiting', trusted: true, certificate: null });
          },
          (error: unknown) => {
            const other = trustable(error);
            if (other) {
              change(row.camera.id, {
                status: 'trust',
                certificate: other.certificate,
                changed: true,
                ticked: true,
              });
            } else {
              change(row.camera.id, { status: 'failed', failure: describeError(error) });
            }
          },
        )
        .finally(() => {
          active.current -= 1;
          pumpAgain.current();
          settle();
        });
    }
    // Every certificate may have been refused at once: nothing is left that needs the login.
    settle();
  }

  function anotherLogin() {
    setTargets(
      new Set(rowsRef.current.filter((row) => row.status === 'failed').map((row) => row.camera.id)),
    );
    setUsername('');
    setPhase('login');
  }

  function leave() {
    report();
    onClose();
  }

  function stop() {
    stopped.current = true;
    login.current = null;
    rowsRef.current = rowsRef.current.map((row) =>
      row.status === 'waiting' || row.status === 'trust' ? { ...row, status: 'stopped' } : row,
    );
    setRows(rowsRef.current);
    leave();
  }

  function close() {
    const working =
      phase === 'run' && rowsRef.current.some((row) => isBusy(row) || row.status === 'trust');
    if (working) setAsking(true);
    else leave();
  }

  const names = rows.filter((row) => targets.has(row.camera.id));

  if (asking) {
    return (
      <ConfirmDialog
        title="Stop adopting the rest?"
        confirmLabel="Stop"
        destructive
        onConfirm={stop}
        onCancel={() => {
          setAsking(false);
        }}
      >
        Cameras being added right now may still finish. Cameras already adopted stay adopted, and
        the others are not added.
      </ConfirmDialog>
    );
  }

  if (phase === 'login') {
    return (
      <Modal
        title={`Adopt ${String(names.length)} ${names.length === 1 ? 'camera' : 'cameras'}`}
        onClose={close}
      >
        <form onSubmit={start}>
          {/* Four groups: the cameras, the username, the password, how they record. */}
          <Groups className={adoptStyles.wizardBody}>
            <Group>
              <p className={`${adoptStyles.wizardText} ${adoptStyles.textSm}`}>
                One ONVIF login for all of them. It is used for this batch only and is not kept.
              </p>
              <ul
                className={`${adoptStyles.wizardList} ${adoptStyles.textSm}`}
                aria-label="Cameras to adopt"
              >
                {names.map((row) => (
                  <li key={row.camera.id} className={adoptStyles.batchRow}>
                    <Icon icon={Cctv} />
                    <span className={adoptStyles.batchText}>
                      <span className={adoptStyles.batchName} title={row.camera.name}>
                        {row.camera.name}
                      </span>
                    </span>
                    <span className={adoptStyles.cameraRowEnd}>{address(row.camera)}</span>
                  </li>
                ))}
              </ul>
            </Group>
            <TextInput
              label="Username"
              name="onvif-user"
              autoComplete="off"
              {...MACHINE_TEXT}
              value={username}
              onChange={(event) => {
                setUsername(event.target.value);
              }}
            />
            <TextInput
              ref={passwordField}
              label="Password"
              name="onvif-password"
              type={revealed ? 'text' : 'password'}
              autoComplete="new-password"
              {...MACHINE_TEXT}
              onChange={(event) => {
                setHasPassword(event.target.value !== '');
              }}
              trailing={
                <button
                  type="button"
                  className={inputStyles.adornment}
                  aria-label="Show password"
                  aria-pressed={revealed}
                  onClick={() => {
                    setRevealed((shown) => !shown);
                  }}
                >
                  <Icon icon={revealed ? Eye : EyeOff} />
                </button>
              }
            />
            <div>
              <Checkbox
                label="Record with the global settings"
                checked
                readOnly
                disabled
                after={
                  <InfoTip about="Record with the global settings" placement="bottom" align="start">
                    Each camera follows the global settings until you set something for it. The main
                    and sub streams are chosen as when you adopt one camera.
                  </InfoTip>
                }
              />
            </div>
          </Groups>
          <ModalActions>
            <Button block onClick={close}>
              Cancel
            </Button>
            <Button
              variant="primary"
              block
              type="submit"
              disabled={username.trim() === '' || !hasPassword}
            >
              Adopt
            </Button>
          </ModalActions>
        </form>
      </Modal>
    );
  }

  const trusting = rows.filter((row) => row.status === 'trust');
  const running = rows.some(isBusy);
  const failed = rows.filter((row) => row.status === 'failed');
  const adopted = rows.filter((row) => row.status === 'adopted').length;
  const summary = `${String(adopted)} of ${String(rows.length)} adopted${
    failed.length > 0 ? `, ${String(failed.length)} failed` : ''
  }`;

  return (
    <Modal title="Adopting cameras" onClose={close} initialFocus="title">
      <Status className={`${styles.message} ${adoptStyles.batchSummary}`}>{summary}</Status>
      {trusting.length > 0 && (
        <section className={adoptStyles.batchSection} aria-label="Trust these certificates">
          <h3 className={adoptStyles.certificateHeading}>Trust these certificates</h3>
          <p className={`${adoptStyles.wizardHint} ${adoptStyles.textSm}`}>
            These cameras answer over HTTPS with a certificate this server does not know. Compare
            each fingerprint with the one on the camera’s own web page or label. Once trusted,
            Bullseye accepts only that certificate from the camera.
          </p>
          <ul className={adoptStyles.batchList}>
            {trusting.map((row) =>
              row.certificate ? (
                <li key={row.camera.id} className={adoptStyles.batchTrustItem}>
                  <Checkbox
                    label={
                      <span className={adoptStyles.batchRow}>
                        <Icon icon={Cctv} />
                        <span className={adoptStyles.batchText}>
                          <span className={adoptStyles.batchName} title={row.camera.name}>
                            {row.camera.name}
                          </span>
                          <span className={adoptStyles.batchDetail}>{address(row.camera)}</span>
                        </span>
                      </span>
                    }
                    checked={row.ticked}
                    onChange={(event) => {
                      change(row.camera.id, { ticked: event.target.checked });
                    }}
                  />
                  {row.changed && (
                    <p className={`${adoptStyles.wizardHint} ${adoptStyles.textSm}`}>
                      This camera now presents another certificate than before.
                    </p>
                  )}
                  <CertificateFacts certificate={row.certificate} />
                </li>
              ) : null,
            )}
          </ul>
          <div className={adoptStyles.batchSection}>
            <Button variant="primary" block onClick={trustListed}>
              Trust all listed
            </Button>
          </div>
        </section>
      )}
      <ul className={adoptStyles.batchList} aria-label="Cameras">
        {rows
          .filter((row) => targets.has(row.camera.id) || row.status === 'adopted')
          .map((row) => {
            const name = row.device?.name ?? row.camera.name;
            const reason = row.status === 'failed' ? row.failure : null;
            return (
              <li key={row.camera.id} className={adoptStyles.batchRow} data-status={row.status}>
                <Icon icon={Cctv} />
                <div className={adoptStyles.batchText}>
                  <span className={adoptStyles.batchName} title={name}>
                    {name}
                  </span>
                  {/* The reason, then its detail on a line of its own: both wrap inside the row. */}
                  {reason && <span className={adoptStyles.batchDetail}>{reason.title}</span>}
                  {reason?.detail && (
                    <span className={adoptStyles.batchDetail}>{reason.detail}</span>
                  )}
                  {/* The causes the detail leads to, as the single flow's ErrorBlock lists them. */}
                  {reason?.hints && reason.hints.length > 0 && (
                    <ul
                      className={`${adoptStyles.batchDetail} ${adoptStyles.batchHints}`}
                      aria-label={t('adoptMany.causes')}
                    >
                      {reason.hints.map((hint, index) => (
                        <li key={`${String(index)}-${hint}`}>{hint}</li>
                      ))}
                    </ul>
                  )}
                </div>
                <StatusText tone={TONES[row.status]} className={adoptStyles.batchStatus}>
                  {WORDS[row.status]}
                </StatusText>
              </li>
            );
          })}
      </ul>
      <ModalActions>
        {/* One camera has its own steps, which ask for the login too: one way on. Several: each by
            itself, or all again with another login. */}
        {!running && failed.length === 1 && (
          <Button
            block
            onClick={() => {
              onOneByOne(failed.map((row) => row.camera));
            }}
          >
            {t('adoptMany.tryAgain')}
          </Button>
        )}
        {!running && failed.length > 1 && (
          <>
            <Button
              block
              onClick={() => {
                onOneByOne(failed.map((row) => row.camera));
              }}
            >
              {t('adoptMany.tryEachAgain')}
            </Button>
            <Button block onClick={anotherLogin}>
              {t('adoptMany.changeLogin')}
            </Button>
          </>
        )}
        {running || trusting.length > 0 ? (
          <Button block onClick={close}>
            Stop
          </Button>
        ) : (
          <Button variant="primary" block onClick={leave}>
            Done
          </Button>
        )}
      </ModalActions>
    </Modal>
  );
}

/** Thrown inside a camera's job when the batch was stopped between its calls. */
class Stopped extends Error {}
