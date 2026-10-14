import { Cctv, Eye, EyeOff } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState, type SubmitEvent } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import {
  PROBLEM_CAMERA_LOGIN_REFUSED,
  PROBLEM_VALIDATION,
  type Adoption,
  type Device,
  type DiscoveredCamera,
  type StreamTest,
  type StreamTestResult,
} from '../api/types';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { Modal, ModalActions } from '../components/Modal';
import { Select } from '../components/Select';
import { Status } from '../components/Status';
import { TextInput } from '../components/TextInput';
import inputStyles from '../components/TextInput.module.css';
import { describeError, type ErrorMessage } from './errors';
import { formatProfile, formatResolution } from './format';
import styles from './screens.module.css';

/**
 * The adoption wizard as one modal (tech spec, "Discovery and adoption"): find a camera (or
 * add one by its stream addresses), log in with its ONVIF credential, assign the main and sub
 * streams, then test them. Recording starts only from a test that passed.
 */
type Step =
  | { name: 'find' }
  | { name: 'login'; camera: DiscoveredCamera }
  | { name: 'manual' }
  | { name: 'roles'; adoption: Adoption }
  // `from` is where Back goes: a camera added by address with one stream has no roles to assign.
  | { name: 'test'; adoption: Adoption; from: 'roles' | 'manual' };

export interface AdoptModalProps {
  onClose: () => void;
  onAdopted: (device: Device) => void;
}

/*
 * Free text typed for a machine, not prose and not a login for this site: the browser
 * must not correct it, capitalise it, or offer to save or fill it.
 */
const MACHINE_TEXT = { spellCheck: false, autoCapitalize: 'none', autoCorrect: 'off' } as const;

function Problem({ id, message }: { id?: string; message: ErrorMessage }) {
  return (
    <div id={id} role="alert" className={`${styles.alert} ${styles.textSm}`}>
      <strong>{message.title}</strong>
      {message.detail && <div>{message.detail}</div>}
      {message.hints && message.hints.length > 0 && (
        <ul>
          {message.hints.map((hint) => (
            <li key={hint}>{hint}</li>
          ))}
        </ul>
      )}
    </div>
  );
}

export function AdoptModal({ onClose, onAdopted }: AdoptModalProps) {
  const api = useApi();
  const [step, setStep] = useState<Step>({ name: 'find' });
  // The adoption that exists on the server and is not confirmed: the one to delete on leaving.
  const openAdoption = useRef<string | null>(null);
  // True once the modal is gone, for a login whose answer arrives after that.
  const closed = useRef(false);
  // What was typed in the manual form, for coming back to it from the test. Never the password.
  const [manualDraft, setManualDraft] = useState<ManualDraft>(NO_DRAFT);

  // Nobody is left to tell if the delete fails; the server expires abandoned adoptions.
  const abandon = useCallback(
    (id: string) => {
      api.cancelAdoption(id).catch(() => undefined);
    },
    [api],
  );

  // Every way out ends here: Cancel, Escape, the close button, the backdrop, and the
  // screen going away all unmount the modal.
  useEffect(() => {
    // In development React mounts, unmounts and mounts again; this mount is the live one.
    closed.current = false;
    return () => {
      closed.current = true;
      const id = openAdoption.current;
      if (id === null) return;
      openAdoption.current = null;
      abandon(id);
    };
  }, [abandon]);

  switch (step.name) {
    case 'find':
      return (
        <FindStep
          onClose={onClose}
          onPick={(camera) => {
            setStep({ name: 'login', camera });
          }}
          onManual={() => {
            setStep({ name: 'manual' });
          }}
        />
      );
    case 'manual':
      return (
        <ManualStep
          draft={manualDraft}
          onClose={onClose}
          onBack={() => {
            setStep({ name: 'find' });
          }}
          onStarted={(adoption, draft) => {
            // As for a login that was answered after the modal closed.
            if (closed.current) {
              abandon(adoption.id);
              return;
            }
            setManualDraft(draft);
            openAdoption.current = adoption.id;
            setStep(
              adoption.profiles.length === 1
                ? { name: 'test', adoption, from: 'manual' }
                : { name: 'roles', adoption },
            );
          }}
        />
      );
    case 'login':
      return (
        <LoginStep
          camera={step.camera}
          onClose={onClose}
          onLoggedIn={(adoption) => {
            // The modal was closed while the camera was still answering: the adoption
            // exists on the server all the same, with the credential, and nobody will use it.
            if (closed.current) {
              abandon(adoption.id);
              return;
            }
            openAdoption.current = adoption.id;
            setStep({ name: 'roles', adoption });
          }}
        />
      );
    case 'roles':
      return (
        <RolesStep
          adoption={step.adoption}
          onClose={onClose}
          onAssigned={(adoption) => {
            setStep({ name: 'test', adoption, from: 'roles' });
          }}
        />
      );
    case 'test':
      return (
        <TestStep
          adoption={step.adoption}
          onClose={onClose}
          onBack={() => {
            if (step.from === 'roles') {
              setStep({ name: 'roles', adoption: step.adoption });
              return;
            }
            // Nothing to choose in between: the form again, and this adoption, which holds
            // the camera's login, is forgotten. Sending the form makes a new one.
            openAdoption.current = null;
            abandon(step.adoption.id);
            setStep({ name: 'manual' });
          }}
          onConfirmed={(device) => {
            openAdoption.current = null;
            onAdopted(device);
          }}
        />
      );
  }
}

type Discovery =
  | { status: 'looking' }
  | { status: 'failed'; error: unknown }
  | { status: 'done'; cameras: DiscoveredCamera[] };

function FindStep({
  onClose,
  onPick,
  onManual,
}: {
  onClose: () => void;
  onPick: (camera: DiscoveredCamera) => void;
  onManual: () => void;
}) {
  const api = useApi();
  const [discovery, setDiscovery] = useState<Discovery>({ status: 'looking' });
  const [address, setAddress] = useState('');
  const [probing, setProbing] = useState(false);
  const [probeError, setProbeError] = useState<unknown>(null);
  const list = useRef<HTMLUListElement>(null);
  const addressField = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let current = true;
    api.listDiscoveredCameras().then(
      (cameras) => {
        if (current) setDiscovery({ status: 'done', cameras });
      },
      (error: unknown) => {
        if (current) setDiscovery({ status: 'failed', error });
      },
    );
    return () => {
      current = false;
    };
  }, [api]);

  // The dialog opens before the list exists, with the focus on the dialog itself.
  // When discovery ends, the focus goes to the first camera, or to the address field
  // when there is none. A user who has already moved on is left alone.
  useEffect(() => {
    if (discovery.status === 'looking') return;
    if (document.activeElement?.getAttribute('role') !== 'dialog') return;
    (list.current?.querySelector('button') ?? addressField.current)?.focus();
  }, [discovery.status]);

  function probe(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const wanted = address.trim();
    if (wanted === '' || probing) return;
    setProbing(true);
    setProbeError(null);
    api.probeCamera({ address: wanted }).then(onPick, (error: unknown) => {
      setProbing(false);
      setProbeError(error);
    });
  }

  const cameras = discovery.status === 'done' ? discovery.cameras : null;

  return (
    <Modal title="Add camera" onClose={onClose} initialFocus="dialog">
      <p className={`${styles.intro} ${styles.textSm}`}>
        Cameras found on your network that are not adopted yet. Choose one to adopt it.
      </p>
      <Status className={styles.message}>
        {discovery.status === 'looking' ? 'Looking for cameras…' : null}
      </Status>
      {discovery.status === 'failed' && <Problem message={describeError(discovery.error)} />}
      {cameras?.length === 0 && <p className={styles.message}>No new cameras were found.</p>}
      {cameras && cameras.length > 0 && (
        <ul ref={list} className={styles.cameraList} aria-label="Cameras found">
          {cameras.map((camera) => (
            <li key={camera.id}>
              <button
                type="button"
                className={styles.cameraRow}
                onClick={() => {
                  onPick(camera);
                }}
              >
                <Icon icon={Cctv} />
                {camera.name}
                <span className={styles.cameraRowEnd}>{camera.address}</span>
              </button>
            </li>
          ))}
        </ul>
      )}

      {/* Discovery is multicast and stops at the subnet; an address reaches further. */}
      <form className={styles.addByAddress} onSubmit={probe}>
        <TextInput
          ref={addressField}
          label="Add by address"
          name="camera-address"
          placeholder="IP address or host name"
          autoComplete="off"
          {...MACHINE_TEXT}
          value={address}
          onChange={(event) => {
            setAddress(event.target.value);
          }}
        />
        <Button type="submit" disabled={address.trim() === '' || probing}>
          Find
        </Button>
      </form>
      {probeError !== null && <Problem message={describeError(probeError)} />}
      <Button variant="text" onClick={onManual}>
        Camera without ONVIF
      </Button>

      <ModalActions>
        <Button block onClick={onClose}>
          Cancel
        </Button>
      </ModalActions>
    </Modal>
  );
}

function LoginStep({
  camera,
  onClose,
  onLoggedIn,
}: {
  camera: DiscoveredCamera;
  onClose: () => void;
  onLoggedIn: (adoption: Adoption) => void;
}) {
  const api = useApi();
  const alertId = useId();
  const [username, setUsername] = useState('');
  // The password lives in the input only: it is read once, when the form is sent, and the
  // field is emptied then. State holds whether there is one, which is all the button needs.
  const passwordField = useRef<HTMLInputElement>(null);
  const [hasPassword, setHasPassword] = useState(false);
  const [revealed, setRevealed] = useState(false);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<ErrorMessage | null>(null);
  const complete = username.trim() !== '' && hasPassword;
  // Only this problem type says the credential is wrong. A status proves nothing:
  // a 401 here would be the user's own session, not the camera's answer.
  const refused = failure?.type === PROBLEM_CAMERA_LOGIN_REFUSED;

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!complete || pending) return;
    const password = passwordField.current?.value ?? '';
    if (passwordField.current) passwordField.current.value = '';
    setHasPassword(false);
    setPending(true);
    setFailure(null);
    api
      .startAdoption({ cameraId: camera.id, username: username.trim(), password })
      .then(onLoggedIn, (error: unknown) => {
        setPending(false);
        setFailure(describeError(error));
      });
  }

  return (
    <Modal title="New camera found" onClose={onClose}>
      <form onSubmit={submit}>
        <div className={styles.picture} aria-hidden="true" />
        <div className={styles.caption}>{camera.name}</div>
        <div className={`${styles.subCaption} ${styles.textSm}`}>
          {camera.model} at {camera.address}
        </div>
        <p className={`${styles.intro} ${styles.textSm}`}>
          Enter the ONVIF credential of the camera to complete the adoption.
        </p>
        {/*
          The camera's credential, not a login for this site. The names and the
          autocomplete values keep a password manager from filling in the user's own
          password, or from offering to save the camera's as the login for this address.
          They stay the same when the password is shown as text.
        */}
        <div className={styles.fields}>
          <TextInput
            label="Username"
            name="onvif-user"
            autoComplete="off"
            {...MACHINE_TEXT}
            invalid={refused}
            aria-describedby={refused ? alertId : undefined}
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
            invalid={refused}
            aria-describedby={refused ? alertId : undefined}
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
        </div>
        {failure && <Problem id={alertId} message={failure} />}
        <ModalActions>
          <Button block onClick={onClose}>
            Cancel
          </Button>
          <Button variant="primary" block type="submit" disabled={!complete || pending}>
            {pending ? 'Connecting…' : 'Proceed'}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

function RolesStep({
  adoption,
  onClose,
  onAssigned,
}: {
  adoption: Adoption;
  onClose: () => void;
  onAssigned: (adoption: Adoption) => void;
}) {
  const api = useApi();
  const [main, setMain] = useState(adoption.roles.mainProfileToken);
  const [sub, setSub] = useState(adoption.roles.subProfileToken);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<ErrorMessage | null>(null);

  const options = adoption.profiles.map((profile) => ({
    value: profile.token,
    label: `${profile.name} (${formatResolution(profile)})`,
  }));

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending) return;
    setPending(true);
    setFailure(null);
    api
      .assignRoles(adoption.id, { mainProfileToken: main, subProfileToken: sub })
      .then(onAssigned, (error: unknown) => {
        setPending(false);
        setFailure(describeError(error));
      });
  }

  return (
    <Modal title="Assign streams" onClose={onClose}>
      <form onSubmit={submit}>
        <p className={`${styles.intro} ${styles.textSm}`}>
          {adoption.camera.name} offers these stream profiles. The main stream is recorded and shown
          fullscreen; the sub stream is used in the grid and for detection.
        </p>
        <ul className={styles.profileList} aria-label="Stream profiles">
          {adoption.profiles.map((profile) => (
            <li key={profile.token} className={styles.profileRow}>
              <span>{profile.name}</span>
              <span>{formatProfile(profile)}</span>
            </li>
          ))}
        </ul>
        <div className={styles.fields}>
          <Select
            label="Main stream"
            options={options}
            value={main}
            onChange={(event) => {
              setMain(event.target.value);
            }}
          />
          <Select
            label="Sub stream"
            options={options}
            value={sub}
            onChange={(event) => {
              setSub(event.target.value);
            }}
          />
        </div>
        {failure && <Problem message={failure} />}
        <ModalActions>
          <Button block onClick={onClose}>
            Cancel
          </Button>
          <Button variant="primary" block type="submit" disabled={pending}>
            Continue
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

const megabits = (kbps: number) => `${(kbps / 1000).toFixed(1)} Mbit/s`;

function size(bytes: number): string {
  return bytes >= 1e12 ? `${(bytes / 1e12).toFixed(1)} TB` : `${Math.round(bytes / 1e9)} GB`;
}

/**
 * The codec in words. The server sends the codec string of the stream (`hvc1.1.6.L150.90`); a
 * camera's own wording (`H.265`) passes through the same test. What is neither is not shown raw:
 * the text came from a camera.
 */
function codecName(codec: string): string {
  if (/^(hvc1|hev1)\b|265|hevc/i.test(codec)) return 'H.265';
  if (/^(avc1|avc3)\b|264/i.test(codec)) return 'H.264';
  return 'Other codec';
}

function facts(stream: StreamTestResult): string {
  const picture = [
    stream.codec === null ? null : codecName(stream.codec),
    stream.width === null || stream.height === null ? null : `${stream.width}×${stream.height}`,
    stream.frameRate === null ? null : `${Math.round(stream.frameRate)} fps`,
  ].filter((part) => part !== null);
  return picture.join(', ');
}

const roleName = (stream: Pick<StreamTestResult, 'role'>) =>
  stream.role === 'main' ? 'Main' : 'Sub';

function TestStep({
  adoption,
  onClose,
  onBack,
  onConfirmed,
}: {
  adoption: Adoption;
  onClose: () => void;
  onBack: () => void;
  onConfirmed: (device: Device) => void;
}) {
  const api = useApi();
  const [result, setResult] = useState<StreamTest | null>(null);
  const [testing, setTesting] = useState(true);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<ErrorMessage | null>(null);
  const [round, setRound] = useState(0);

  // The test runs when the step opens and again on "Test again". While it runs on the server,
  // the adoption's preview sockets deliver video, which is what the tile will show.
  useEffect(() => {
    let current = true;
    api.testAdoption(adoption.id).then(
      (answer) => {
        if (!current) return;
        setResult(answer);
        setTesting(false);
      },
      (error: unknown) => {
        if (!current) return;
        setResult(null);
        setTesting(false);
        setFailure(describeError(error));
      },
    );
    return () => {
      current = false;
    };
  }, [api, adoption.id, round]);

  function testAgain() {
    setTesting(true);
    setFailure(null);
    setRound((was) => was + 1);
  }

  function confirm() {
    setPending(true);
    setFailure(null);
    api.confirmAdoption(adoption.id).then(onConfirmed, (error: unknown) => {
      setPending(false);
      setFailure(describeError(error));
    });
  }

  const streams = result?.streams ?? [];
  const broken = streams.filter((stream) => !stream.connected);
  const perDay = result?.storageBytesPerDay ?? null;
  const whose = streams.length > 1 ? 'both streams' : 'the stream';
  const previewStream = streams.some((stream) => stream.role === 'sub' && stream.connected)
    ? 'sub'
    : 'main';

  let status: string | null = null;
  if (testing) {
    status = 'Connecting to both streams and measuring them. This takes up to twenty seconds.';
  } else if (result?.passed) {
    status = streams.length > 1 ? 'Both streams work.' : 'The stream works.';
  }

  return (
    <Modal title="Test streams" onClose={onClose}>
      <Status className={`${styles.message} ${styles.wizardStatus}`}>{status}</Status>
      {streams.some((stream) => stream.connected) && (
        // Task 33's LiveTile takes this place, given api.previewUrl(adoption.id, previewStream).
        <figure className={styles.wizardPreview}>
          <div className={styles.wizardPreviewPicture} aria-hidden="true" />
          <figcaption className={`${styles.wizardPreviewCaption} ${styles.textSm}`}>
            {roleName({ role: previewStream })} stream
          </figcaption>
        </figure>
      )}
      {result && (
        <table className={styles.factTable} aria-label="Measured streams">
          <thead className="sr-only">
            <tr>
              <th scope="col">Stream</th>
              <th scope="col">Picture</th>
              <th scope="col">Keyframes</th>
              <th scope="col">Bitrate</th>
            </tr>
          </thead>
          <tbody>
            {streams.map((stream) => (
              <tr key={stream.role}>
                <th scope="row">{roleName(stream)}</th>
                <td>{stream.connected ? facts(stream) : 'Not connected'}</td>
                <td>
                  {stream.gopSeconds === null
                    ? ''
                    : `Keyframe every ${Number(stream.gopSeconds.toFixed(1))} s`}
                </td>
                <td>{stream.bitrateKbps === null ? '' : megabits(stream.bitrateKbps)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {perDay !== null && (
        <p className={`${styles.wizardNote} ${styles.textSm}`}>
          About {size(perDay)} a day for {whose}, {size(perDay * 30)} for 30 days.
        </p>
      )}
      {streams.some((stream) => stream.gopSeconds !== null && stream.gopSeconds > 4) && (
        <p className={`${styles.wizardNote} ${styles.textSm}`}>
          A keyframe every few seconds makes a tile start more slowly. A shorter interval can be set
          in the camera.
        </p>
      )}
      {broken.length > 0 && (
        <div role="alert" className={`${styles.alert} ${styles.textSm}`}>
          <strong>Recording cannot start yet</strong>
          <ul>
            {broken.map((stream) => (
              <li key={stream.role}>
                {roleName(stream)}: {stream.problem ?? 'The stream did not connect.'}
              </li>
            ))}
          </ul>
        </div>
      )}
      {failure && <Problem message={failure} />}
      <ModalActions>
        <Button block onClick={onBack} disabled={pending}>
          Back
        </Button>
        <Button block onClick={testAgain} disabled={testing || pending}>
          Test again
        </Button>
        <Button
          variant="primary"
          block
          onClick={confirm}
          disabled={testing || pending || result?.passed !== true}
        >
          Start recording
        </Button>
      </ModalActions>
    </Modal>
  );
}

/** What the manual form keeps when the user comes back to it. The password is never in it. */
interface ManualDraft {
  name: string;
  mainAddress: string;
  subAddress: string;
  username: string;
}

const NO_DRAFT: ManualDraft = { name: '', mainAddress: '', subAddress: '', username: '' };

/** The fields the server can refuse, in the order the page shows them. */
const MANUAL_FIELDS = ['name', 'mainAddress', 'subAddress'] as const;
type ManualField = (typeof MANUAL_FIELDS)[number];

function ManualStep({
  draft,
  onClose,
  onBack,
  onStarted,
}: {
  draft: ManualDraft;
  onClose: () => void;
  onBack: () => void;
  onStarted: (adoption: Adoption, draft: ManualDraft) => void;
}) {
  const api = useApi();
  const [form, setForm] = useState(draft);
  const [errors, setErrors] = useState<Partial<Record<ManualField, string>>>({});
  const [failure, setFailure] = useState<ErrorMessage | null>(null);
  const [pending, setPending] = useState(false);
  // The camera's password lives in its input only: read once when the form is sent, then emptied.
  const password = useRef<HTMLInputElement>(null);
  const nameInput = useRef<HTMLInputElement>(null);
  const mainInput = useRef<HTMLInputElement>(null);
  const subInput = useRef<HTMLInputElement>(null);
  const inputOf = { name: nameInput, mainAddress: mainInput, subAddress: subInput };
  const set = (field: keyof ManualDraft) => (event: { target: { value: string } }) => {
    const { value } = event.target;
    setForm((was) => ({ ...was, [field]: value }));
    // A complaint is about what was typed; typing again withdraws it.
    setErrors((was) => (field in was ? { ...was, [field]: undefined } : was));
  };
  const complete = form.name.trim() !== '' && form.mainAddress.trim() !== '';

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!complete || pending) return;
    const secret = password.current?.value ?? '';
    if (password.current) password.current.value = '';
    setPending(true);
    setErrors({});
    setFailure(null);
    const sent: ManualDraft = {
      name: form.name.trim(),
      mainAddress: form.mainAddress.trim(),
      subAddress: form.subAddress.trim(),
      username: form.username,
    };
    api
      .startManualAdoption({
        name: sent.name,
        mainAddress: sent.mainAddress,
        subAddress: sent.subAddress === '' ? null : sent.subAddress,
        username: sent.username,
        password: secret,
      })
      .then(
        (adoption) => {
          onStarted(adoption, sent);
        },
        (error: unknown) => {
          setPending(false);
          if (
            error instanceof ApiError &&
            error.problem.type === PROBLEM_VALIDATION &&
            error.problem.errors
          ) {
            const found: Partial<Record<ManualField, string>> = {};
            const rest: string[] = [];
            for (const entry of error.problem.errors) {
              const field = MANUAL_FIELDS.find((candidate) => candidate === entry.path);
              if (field && found[field] === undefined) found[field] = entry.message;
              else rest.push(entry.message);
            }
            setErrors(found);
            if (rest.length > 0) setFailure({ title: error.problem.title, hints: rest });
            const first = MANUAL_FIELDS.find((field) => found[field] !== undefined);
            if (first) inputOf[first].current?.focus();
          } else {
            setFailure(describeError(error));
          }
        },
      );
  }

  return (
    <Modal title="Add by stream address" onClose={onClose}>
      <form onSubmit={submit} noValidate className={styles.fields}>
        <p className={`${styles.intro} ${styles.textSm}`}>
          For a camera without usable ONVIF. Give its RTSP addresses without a login in them, and
          the login below.
        </p>
        <TextInput
          ref={nameInput}
          label="Name"
          name="camera-name"
          autoComplete="off"
          value={form.name}
          error={errors.name}
          onChange={set('name')}
        />
        <TextInput
          ref={mainInput}
          label="Main stream address"
          name="camera-main-address"
          placeholder="rtsp://…"
          {...MACHINE_TEXT}
          autoComplete="off"
          value={form.mainAddress}
          error={errors.mainAddress}
          onChange={set('mainAddress')}
        />
        <TextInput
          ref={subInput}
          label="Sub stream address (optional)"
          name="camera-sub-address"
          placeholder="rtsp://…"
          {...MACHINE_TEXT}
          autoComplete="off"
          value={form.subAddress}
          error={errors.subAddress}
          onChange={set('subAddress')}
        />
        <TextInput
          label="Camera username (optional)"
          name="camera-user"
          {...MACHINE_TEXT}
          autoComplete="off"
          value={form.username}
          onChange={set('username')}
        />
        <TextInput
          ref={password}
          label="Camera password (optional)"
          name="camera-password"
          type="password"
          {...MACHINE_TEXT}
          autoComplete="new-password"
        />
        {failure && <Problem message={failure} />}
        <ModalActions>
          <Button block onClick={onBack} disabled={pending}>
            Back
          </Button>
          <Button variant="primary" block type="submit" disabled={pending || !complete}>
            Continue
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
