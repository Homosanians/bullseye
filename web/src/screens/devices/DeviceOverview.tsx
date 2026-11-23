import { Clock, Film, Video } from 'lucide-react';
import { useContext, useEffect, useId, useRef, useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import {
  PROBLEM_CERTIFICATE_NOT_SHOWN,
  PROBLEM_FOOTAGE_NOT_DELETED,
  PROBLEM_VALIDATION,
  type CameraCertificate,
  type Device,
  type DeviceStream,
} from '../../api/types';
import { ActionLinks, StatusText } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import type { SaveFailure } from '../../components/saveFailure';
import { Modal, ModalActions } from '../../components/Modal';
import { RadioGroup } from '../../components/Radio';
import { Status } from '../../components/Status';
import { Readings, SoftLink, type Reading } from '../../components/Readings';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { TextInput } from '../../components/TextInput';
import { codecWords } from '../../video/codecs';
import { Problem } from '../AdoptModal';
import { CameraAudioCard } from '../audio/CameraAudioCard';
import { CameraClockCard, CameraSettingsContext } from './CameraClockCard';
import { CameraEventsCard } from './CameraEventsCard';
import { HealthStrip } from './HealthStrip';
import { CertificateFacts, fingerprintLines } from '../CertificateFacts';
import {
  STREAM_LOGIN_FIELDS,
  StreamLoginFields,
  type StreamLoginDraft,
  type StreamLoginField,
} from '../CameraLoginFields';
import { isUnreachable, statusWord } from '../deviceLook';
import { takeLinkLogin } from '../streamLogin';
import { describeError, type ErrorMessage } from '../errors';
import { RECORDING_MODE_LABEL, statusLabel } from '../format';
import { LiveTile } from '../LiveTile';
import screenStyles from '../screens.module.css';
import { RelativeTime } from './RelativeTime';
import type { CameraHealth } from './deviceFilters';
import styles from './devices.module.css';

/** "3840×2160, H.265, 20 fps", leaving out what is not measured yet. */
function streamFacts(stream: DeviceStream | undefined): string {
  if (!stream) return 'None';
  const parts = [
    stream.width && stream.height ? `${stream.width}×${stream.height}` : null,
    stream.codec ? codecWords(stream.codec) : null,
    stream.frameRate ? `${stream.frameRate} fps` : null,
  ].filter((part): part is string => part !== null);
  return parts.length > 0 ? parts.join(', ') : 'Not measured yet';
}

const RECORDS: Record<Device['recordingMode'], string> = {
  always: 'Records always',
  events: 'Records events',
  never: 'Not recorded',
};

export interface DeviceOverviewProps {
  device: Device;
  health: CameraHealth;
  /** Says a change in the screen's polite region. */
  announce: (text: string) => void;
  onRenamed: (device: Device) => void;
  /** After a new login was taken: the screen reads the list and health again. */
  onLoginReplaced: () => void;
  /** After the camera's new HTTPS certificate was trusted: the camera as the server returned it. */
  onCertificateTrusted: (device: Device) => void;
  onRemoved: () => void;
}

/**
 * A camera's Overview tab on Devices: its live picture (the sub stream, small, no switch), reading
 * chips, a link to its recordings, the facts (never a login: the server sends none), and the text
 * actions Rename, Replace login and Remove camera.
 */
export function DeviceOverview({
  device,
  health,
  announce,
  onRenamed,
  onLoginReplaced,
  onCertificateTrusted,
  onRemoved,
}: DeviceOverviewProps) {
  const canPlay = usePermissions().has('playback');
  const api = useApi();
  const [dialog, setDialog] = useState<'rename' | 'login' | 'certificate' | null>(null);
  const offered = device.offeredCertificate ?? null;
  const trusted = device.certificate ?? null;
  // The box refuses a certificate its setting does not allow: nothing to compare or trust again.
  const refusedBySetting =
    offered !== null &&
    (health.certificateRefused !== null || offered.sha256 === (trusted?.sha256 ?? null));
  // A changed certificate the camera's saved setting would refuse to trust: no trust offered.
  const cameraSettings = useContext(CameraSettingsContext);
  const requiresTrusted = cameraSettings?.stored('cameras.tls_trust')?.value === 'require_trusted';
  // PTZ controls switched off (`ptz.enabled`): the box still asks the camera what it can do, and a camera that reports PTZ says so here.
  const { t } = useTranslation('core');
  const ptzOff = cameraSettings?.stored('ptz.enabled')?.value === false;
  const [reportsPtz, setReportsPtz] = useState(false);
  useEffect(() => {
    if (!ptzOff) return;
    let current = true;
    api.getPtzCapabilities(device.id).then(
      (caps) => {
        if (current) setReportsPtz(caps.switchedOff === true);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, device.id, ptzOff]);
  const [removeFailure, setRemoveFailure] = useState<ErrorMessage | null>(null);
  const [removing, setRemoving] = useState(false);
  // An admin chooses what becomes of the footage; keeping it, as before, is the default.
  const { isAdmin } = usePermissions();
  const [footageChoice, setFootageChoice] = useState<FootageChoice>('keep');
  const [removeOpen, setRemoveOpen] = useState(false);
  // The camera went and its footage did not (`footage-not-deleted`): the dialog now deletes the footage.
  const [footageLeft, setFootageLeft] = useState(false);
  const [footageFailure, setFootageFailure] = useState<SaveFailure | null>(null);
  const failureOn = (reason: string): SaveFailure => ({
    reason,
    onEnd: () => {
      setFootageFailure(null);
    },
  });
  const main = device.streams.find((stream) => stream.role === 'main');
  const sub = device.streams.find((stream) => stream.role === 'sub');
  const shown = sub ?? main;

  const readings: Reading[] = [
    {
      key: 'status',
      text: statusLabel(device.status),
      tone: statusWord(device.status),
    },
    { key: 'mode', icon: Video, text: RECORDS[device.recordingMode] },
    {
      key: 'event',
      icon: Clock,
      text:
        device.lastEventAt === null ? (
          'No events yet'
        ) : (
          <>
            Event <RelativeTime at={device.lastEventAt} />
          </>
        ),
    },
  ];

  const recorder: KeyValueItem = {
    key: 'recorder',
    label: 'Recorder',
    value: !health.known ? (
      'Not known now'
    ) : health.needsLogin !== null ? (
      // Its login cannot be opened: what it runs (the last login, or nothing) is the callout's.
      <StatusText tone="warning">Waiting for its login</StatusText>
    ) : health.problems.length === 0 ? (
      <StatusText tone="success">Runs what was asked</StatusText>
    ) : (
      <StatusText tone="danger">Not as asked</StatusText>
    ),
  };
  const items: KeyValueItem[] = [
    {
      key: 'status',
      label: 'Status',
      value: <StatusText tone={statusWord(device.status)}>{statusLabel(device.status)}</StatusText>,
      // The reason on its own muted line, never "Connecting: …" (owner: "double colon really?").
      detail: device.statusReason,
    },
    { key: 'model', label: 'Model', value: device.model },
    { key: 'address', label: 'Address', value: device.address },
    { key: 'main', label: 'Main stream', value: streamFacts(main) },
    ...(sub ? [{ key: 'sub', label: 'Sub stream', value: streamFacts(sub) }] : []),
    { key: 'mode', label: 'Recording', value: RECORDING_MODE_LABEL[device.recordingMode] },
    ...(ptzOff && reportsPtz
      ? [{ key: 'ptz', label: t('ptzSwitch.row'), value: t('ptzSwitch.reportsOff') }]
      : []),
    recorder,
    ...(trusted !== null
      ? [
          {
            key: 'certificate',
            label: 'HTTPS certificate',
            value:
              offered !== null ? (
                <StatusText tone="warning">
                  {refusedBySetting ? 'Refused by the setting' : 'Changed, not trusted yet'}
                </StatusText>
              ) : (
                <span aria-label={`Trusted, SHA-256 ${trusted.sha256}`}>
                  Trusted, {fingerprintLines(trusted.sha256)[0]}…
                </span>
              ),
          },
        ]
      : []),
    ...(health.needsLogin !== null
      ? [
          {
            key: 'login',
            label: 'Login',
            value: <StatusText tone="danger">Needs to be entered again</StatusText>,
          },
        ]
      : []),
  ];

  return (
    <div className={styles.overview}>
      <div className={styles.picture}>
        <LiveTile
          deviceId={device.id}
          name={device.name}
          stream={shown?.role ?? 'sub'}
          codec={shown?.codec}
          frameRate={shown?.frameRate}
          offline={isUnreachable(device.status)}
          // The panel's title names the camera; over the picture only its state.
          showName={false}
        />
      </div>
      <Readings label="Readings" items={readings} />
      {canPlay && (
        <SoftLink href={`#/timeline/${encodeURIComponent(device.id)}`} icon={Film}>
          View recordings
        </SoftLink>
      )}
      {health.needsLogin !== null && (
        <Callout
          tone="danger"
          action={
            <Button
              variant="link"
              onClick={() => {
                setDialog('login');
              }}
            >
              Replace login
            </Button>
          }
        >
          {health.needsLogin}
        </Callout>
      )}
      {offered !== null && refusedBySetting && (
        <Callout tone="warning">{CERTIFICATE_REFUSED}</Callout>
      )}
      {offered !== null && !refusedBySetting && requiresTrusted && (
        <Callout tone="warning">{CERTIFICATE_CHANGED_REQUIRE_TRUSTED}</Callout>
      )}
      {offered !== null && !refusedBySetting && !requiresTrusted && (
        <Callout
          tone="warning"
          action={
            <Button
              variant="link"
              aria-haspopup="dialog"
              onClick={() => {
                setDialog('certificate');
              }}
            >
              Trust the new certificate
            </Button>
          }
        >
          {CERTIFICATE_CHANGED}
        </Callout>
      )}
      {health.known && health.problems.length > 0 && (
        <Callout tone="warning">
          {health.problems.map((problem) => (
            <span key={problem} className={styles.problem}>
              {problem}
            </span>
          ))}
        </Callout>
      )}
      <KeyValueList items={items} />
      <HealthStrip cameraId={device.id} />
      <CameraClockCard cameraId={device.id} />
      <CameraEventsCard cameraId={device.id} />
      <CameraAudioCard deviceId={device.id} />
      <ActionLinks label={`Actions for ${device.name}`} className={styles.actions}>
        <Button
          variant="link"
          aria-haspopup="dialog"
          onClick={() => {
            setDialog('rename');
          }}
        >
          Rename
        </Button>
        <Button
          variant="link"
          aria-haspopup="dialog"
          onClick={() => {
            setDialog('login');
          }}
        >
          Replace login
        </Button>
        <Button
          variant="linkDanger"
          aria-haspopup="dialog"
          disabled={removing}
          onClick={() => {
            setFootageLeft(false);
            setFootageFailure(null);
            setRemoveOpen(true);
          }}
        >
          Remove camera
        </Button>
      </ActionLinks>
      {removeOpen && (
        // A ConfirmDialog of its own, not a ConfirmAction: when the camera goes and its footage does not, it stays open with
        // the failure on its button (README rule 23), and pressing it again deletes the footage left behind.
        <ConfirmDialog
          title={`Remove ${device.name}?`}
          confirmLabel={footageLeft ? 'Delete footage' : 'Remove camera'}
          destructive
          busy={removing}
          saveFailure={footageFailure}
          onConfirm={() => {
            setRemoving(true);
            setFootageFailure(null);
            if (footageLeft) {
              api.deleteDeletedCameraFootage(device.id).then(onRemoved, (error: unknown) => {
                setRemoving(false);
                setFootageFailure(failureOn(describeError(error).title));
              });
              return;
            }
            setRemoveFailure(null);
            const footage = isAdmin ? footageChoice : 'keep';
            api.deleteDevice(device.id, footage).then(onRemoved, (error: unknown) => {
              setRemoving(false);
              if (error instanceof ApiError && error.problem.type === PROBLEM_FOOTAGE_NOT_DELETED) {
                // Removed, its footage not deleted yet: the dialog stays to say so and to delete it again.
                setFootageLeft(true);
                setFootageFailure(
                  failureOn('The camera was removed and its footage was not deleted yet.'),
                );
                return;
              }
              setRemoveOpen(false);
              setRemoveFailure(describeError(error));
            });
          }}
          onCancel={() => {
            setRemoveOpen(false);
            // The camera is gone already: the panel goes with it, its footage left in Storage per camera.
            if (footageLeft) onRemoved();
          }}
        >
          {footageLeft ? (
            <p>
              {device.name} was removed. Its footage is still there: delete it here, or later from
              Settings, Storage, Storage per camera.
            </p>
          ) : isAdmin ? (
            <RemoveFootageChoice
              name={device.name}
              value={footageChoice}
              onChange={setFootageChoice}
            />
          ) : (
            <>
              {device.name} stops recording and leaves the list. Its footage is kept until retention
              removes it.
            </>
          )}
        </ConfirmDialog>
      )}
      {removeFailure && (
        <Problem
          message={{
            ...removeFailure,
            title: `${device.name} could not be removed. ${removeFailure.title}.`,
          }}
        />
      )}
      {dialog === 'rename' && (
        <RenameDialog
          device={device}
          onClose={() => {
            setDialog(null);
          }}
          onRenamed={(renamed) => {
            setDialog(null);
            announce(`${device.name} is now called ${renamed.name}.`);
            onRenamed(renamed);
          }}
        />
      )}
      {dialog === 'login' && (
        <ReplaceLoginDialog
          device={device}
          onClose={() => {
            setDialog(null);
          }}
          onReplaced={() => {
            setDialog(null);
            announce(`The login of ${device.name} was replaced. The recorder uses it from now on.`);
            onLoginReplaced();
          }}
        />
      )}
      {dialog === 'certificate' && offered !== null && (
        <TrustNewCertificateDialog
          device={device}
          trusted={trusted}
          offered={offered}
          onClose={() => {
            setDialog(null);
          }}
          onTrusted={(changed) => {
            setDialog(null);
            announce(
              `The new certificate of ${device.name} is trusted. Bullseye accepts only it from now on.`,
            );
            onCertificateTrusted(changed);
          }}
        />
      )}
    </div>
  );
}

/**
 * What the panel says while the camera's setting requires a certificate from an authority the box
 * trusts, and the camera presents one it does not (its own, even one trusted before): not a change,
 * and trusting it again would be refused.
 */
export const CERTIFICATE_REFUSED =
  'The setting requires a certificate from an authority this server trusts, and this camera presents another one, so Bullseye does not connect to its ONVIF service. Recording goes on. Give the camera a trusted certificate, or set its certificate trust to “Trust on first use” in the camera’s settings.';

/** What the panel says while a camera presents another certificate than its trusted one. */
export const CERTIFICATE_CHANGED =
  'This camera presents another HTTPS certificate than the one you trusted, so Bullseye does not connect to its ONVIF service. Recording goes on. Compare the fingerprints before you trust the new one.';

/**
 * The same, while the camera's setting requires a certificate from an authority the server
 * trusts: trusting the new one would be refused, so it is not offered.
 */
export const CERTIFICATE_CHANGED_REQUIRE_TRUSTED =
  'This camera presents another HTTPS certificate than the one you trusted, so Bullseye does not connect to its ONVIF service. Recording goes on. This camera’s setting accepts only certificates the server already trusts.';

/**
 * Trusts the certificate a camera presents now in place of its trusted one: both
 * fingerprints side by side, and the one trusted is the one the box saw, named by its fingerprint.
 * When the camera changed its certificate again meanwhile, that newer one is shown instead.
 */
function TrustNewCertificateDialog({
  device,
  trusted,
  offered,
  onClose,
  onTrusted,
}: {
  device: Device;
  trusted: CameraCertificate | null;
  offered: CameraCertificate;
  onClose: () => void;
  onTrusted: (device: Device) => void;
}) {
  const api = useApi();
  const [shown, setShown] = useState(offered);
  const [changedAgain, setChangedAgain] = useState(false);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<ErrorMessage | null>(null);

  function trust() {
    if (pending) return;
    setPending(true);
    setFailure(null);
    api
      .trustDeviceCertificate(device.id, { sha256: shown.sha256 })
      .then(onTrusted, (caught: unknown) => {
        setPending(false);
        if (caught instanceof ApiError && caught.problem.type === PROBLEM_CERTIFICATE_NOT_SHOWN) {
          const other = caught.problem.certificate;
          if (other && other.sha256 !== shown.sha256) {
            setShown(other);
            setChangedAgain(true);
            return;
          }
        }
        setFailure(describeError(caught));
      });
  }

  return (
    <Modal title="Trust the new certificate?" onClose={onClose}>
      <p className={`${screenStyles.intro} ${screenStyles.textSm}`}>
        {changedAgain
          ? 'The camera changed its certificate again since this window opened. Check this one.'
          : `${device.name} presents another HTTPS certificate than the one you trusted.`}{' '}
        A camera gets a new certificate after a reset or a firmware update, but so would a device
        pretending to be it. Compare the new fingerprint with the one the camera’s own web page
        shows.
      </p>
      {trusted !== null && (
        <section aria-label="Trusted certificate" className={screenStyles.certificateSide}>
          <h3 className={`${screenStyles.certificateHeading} ${screenStyles.textSm}`}>
            Trusted certificate
          </h3>
          <CertificateFacts certificate={trusted} label="Old SHA-256 fingerprint" />
        </section>
      )}
      <section aria-label="New certificate" className={screenStyles.certificateSide}>
        <h3 className={`${screenStyles.certificateHeading} ${screenStyles.textSm}`}>
          New certificate
        </h3>
        <CertificateFacts certificate={shown} label="New SHA-256 fingerprint" />
      </section>
      {failure && <Problem message={failure} />}
      <ModalActions>
        <Button block onClick={onClose}>
          Cancel
        </Button>
        <Button variant="primary" block waiting={pending} onClick={trust}>
          Trust the new certificate
        </Button>
      </ModalActions>
    </Modal>
  );
}

const NAME_LIMIT = 200;

/** Renames a camera; its id, footage and settings stay. A refusal is shown at the field. */
function RenameDialog({
  device,
  onClose,
  onRenamed,
}: {
  device: Device;
  onClose: () => void;
  onRenamed: (device: Device) => void;
}) {
  const api = useApi();
  const [name, setName] = useState(device.name);
  const [error, setError] = useState<string | undefined>(undefined);
  const [failure, setFailure] = useState<ErrorMessage | null>(null);
  const [pending, setPending] = useState(false);
  const field = useRef<HTMLInputElement>(null);
  const trimmed = name.trim();
  const complete = trimmed !== '' && trimmed.length <= NAME_LIMIT;

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!complete || pending) return;
    if (trimmed === device.name) {
      onClose();
      return;
    }
    setPending(true);
    setError(undefined);
    setFailure(null);
    api.renameDevice(device.id, { name: trimmed }).then(onRenamed, (caught: unknown) => {
      setPending(false);
      const own =
        caught instanceof ApiError && caught.problem.type === PROBLEM_VALIDATION
          ? caught.problem.errors?.find((entry) => entry.path === 'name')
          : undefined;
      if (own) {
        setError(own.message);
        field.current?.focus();
      } else {
        setFailure(describeError(caught));
      }
    });
  }

  return (
    <Modal title="Rename camera" onClose={onClose}>
      <form onSubmit={submit} noValidate className={screenStyles.fields}>
        <p className={`${screenStyles.intro} ${screenStyles.textSm}`}>
          The name is how this camera is shown everywhere. Its recordings and settings stay.
        </p>
        <TextInput
          ref={field}
          label="Name"
          name="camera-name"
          autoComplete="off"
          maxLength={NAME_LIMIT}
          value={name}
          error={error}
          onChange={(event) => {
            setName(event.target.value);
            setError(undefined);
          }}
        />
        {failure && <Problem message={failure} />}
        <ModalActions>
          <Button block onClick={onClose}>
            Cancel
          </Button>
          {/* Off with the name as it is, busy while saving (README rule 23). */}
          <Button
            variant="primary"
            block
            type="submit"
            disabled={!complete || trimmed === device.name}
            busy={pending}
          >
            Save
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

const NO_LOGIN: StreamLoginDraft = { mainAddress: '', subAddress: '', username: '' };

/**
 * Gives a camera its stream addresses and login again, with the wizard's fields: the server keeps
 * them sealed and never sends them back, so the form starts empty. The password lives in its
 * input only; a send empties it, except when the server refused only what was typed in a field.
 */
function ReplaceLoginDialog({
  device,
  onClose,
  onReplaced,
}: {
  device: Device;
  onClose: () => void;
  onReplaced: () => void;
}) {
  const api = useApi();
  const [form, setForm] = useState(NO_LOGIN);
  const [errors, setErrors] = useState<Partial<Record<StreamLoginField, string>>>({});
  const [failure, setFailure] = useState<ErrorMessage | null>(null);
  const [pending, setPending] = useState(false);
  const [emptied, setEmptied] = useState(false);
  const mainInput = useRef<HTMLInputElement>(null);
  const subInput = useRef<HTMLInputElement>(null);
  const userInput = useRef<HTMLInputElement>(null);
  const password = useRef<HTMLInputElement>(null);
  const alert = useRef<HTMLDivElement>(null);
  const focusAlert = useRef(false);
  const introId = useId();
  useEffect(() => {
    if (failure && focusAlert.current) alert.current?.focus();
    focusAlert.current = false;
  }, [failure]);
  const complete = form.mainAddress.trim() !== '';
  // Said once a login was taken out of a link and put into the login fields.
  const [loginNote, setLoginNote] = useState<string | null>(null);

  function takeLoginOut(
    field: 'mainAddress' | 'subAddress',
    from: StreamLoginDraft,
  ): StreamLoginDraft {
    const taken = takeLinkLogin(field, from, password);
    if (!taken) return from;
    setEmptied(false);
    setLoginNote(taken.note);
    setForm(taken.next);
    setErrors((was) => ({ ...was, [field]: undefined }));
    return taken.next;
  }

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!complete || pending) return;
    setPending(true);
    setErrors({});
    setFailure(null);
    const forget = () => {
      if (password.current) password.current.value = '';
      setEmptied(true);
    };
    const sent = takeLoginOut('subAddress', takeLoginOut('mainAddress', form));
    const subAddress = sent.subAddress.trim();
    api
      .replaceDeviceLogin(device.id, {
        mainAddress: sent.mainAddress.trim(),
        subAddress: subAddress === '' ? null : subAddress,
        username: sent.username.trim(),
        password: password.current?.value ?? '',
      })
      .then(
        () => {
          forget();
          onReplaced();
        },
        (caught: unknown) => {
          setPending(false);
          if (
            caught instanceof ApiError &&
            caught.problem.type === PROBLEM_VALIDATION &&
            caught.problem.errors
          ) {
            const found: Partial<Record<StreamLoginField, string>> = {};
            const rest: string[] = [];
            for (const entry of caught.problem.errors) {
              const at = STREAM_LOGIN_FIELDS.find((candidate) => candidate === entry.path);
              if (at && found[at] === undefined) found[at] = entry.message;
              else rest.push(entry.message);
            }
            setErrors(found);
            if (rest.length > 0) setFailure({ title: caught.problem.title, hints: rest });
            const first = STREAM_LOGIN_FIELDS.find((at) => found[at] !== undefined);
            const inputs = { mainAddress: mainInput, subAddress: subInput, username: userInput };
            if (first) {
              // Refused before anything was stored: the password stays for the next send.
              inputs[first].current?.focus();
              return;
            }
          } else {
            setFailure(describeError(caught));
          }
          forget();
          focusAlert.current = true;
        },
      );
  }

  return (
    <Modal title={`Replace the login of ${device.name}`} onClose={onClose}>
      <form onSubmit={submit} noValidate className={screenStyles.fields} aria-describedby={introId}>
        <p id={introId} className={`${screenStyles.intro} ${screenStyles.textSm}`}>
          Give the camera&apos;s stream addresses and its login. A login typed into a link is taken
          out of it and kept apart. The recorder keeps them sealed and never shows them again.
        </p>
        <StreamLoginFields
          value={form}
          onChange={(field, text) => {
            setForm((was) => ({ ...was, [field]: text }));
            setErrors((was) => (field in was ? { ...was, [field]: undefined } : was));
          }}
          errors={errors}
          mainInput={mainInput}
          subInput={subInput}
          userInput={userInput}
          password={password}
          passwordGone={emptied}
          onPasswordInput={() => {
            setEmptied(false);
          }}
          onAddressDone={(field) => {
            takeLoginOut(field, form);
          }}
        />
        <Status className={`${screenStyles.wizardNote} ${screenStyles.textSm}`}>{loginNote}</Status>
        {failure && <Problem ref={alert} message={failure} />}
        <ModalActions>
          <Button block onClick={onClose}>
            Cancel
          </Button>
          <Button variant="primary" block type="submit" disabled={!complete} busy={pending}>
            Save login
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

type FootageChoice = 'keep' | 'delete';

const FOOTAGE_CHOICES: readonly { value: FootageChoice; label: string }[] = [
  { value: 'keep', label: 'Keep footage until space needs it' },
  { value: 'delete', label: 'Delete its footage too' },
];

/**
 * The removal's question to an admin: keep the footage until space needs it,
 * as before and by default each time the dialog opens, or delete it with the camera. Deleting
 * says it cannot be undone and that what open cases hold stays.
 */
function RemoveFootageChoice({
  name,
  value,
  onChange,
}: {
  name: string;
  value: FootageChoice;
  onChange: (value: FootageChoice) => void;
}) {
  // Each time the dialog opens it starts from keeping the footage.
  useEffect(() => {
    onChange('keep');
  }, [onChange]);
  return (
    <div className={styles.removeChoice}>
      <p>{name} stops recording and leaves the list.</p>
      <RadioGroup label="Its footage" options={FOOTAGE_CHOICES} value={value} onChange={onChange} />
      <p>
        {value === 'keep'
          ? 'Its footage is kept, and goes first when space is needed.'
          : 'Its recordings and event footage are deleted, but what open cases hold. This cannot be undone.'}
      </p>
    </div>
  );
}
