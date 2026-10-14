import { Cctv, Eye, EyeOff } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState, type SubmitEvent } from 'react';
import { useApi } from '../api/context';
import {
  PROBLEM_CAMERA_LOGIN_REFUSED,
  type Adoption,
  type Device,
  type DiscoveredCamera,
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
 * The adoption wizard's first steps as one modal (tech spec, "Discovery and adoption"):
 * find a camera, log in with its ONVIF credential, assign the main and sub streams,
 * then the Test step, which is a placeholder until the media core can probe a stream.
 */
type Step =
  | { name: 'find' }
  | { name: 'login'; camera: DiscoveredCamera }
  | { name: 'roles'; adoption: Adoption }
  | { name: 'test'; adoption: Adoption };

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
            setStep({ name: 'test', adoption });
          }}
        />
      );
    case 'test':
      return (
        <TestStep
          adoption={step.adoption}
          onClose={onClose}
          onBack={() => {
            setStep({ name: 'roles', adoption: step.adoption });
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
}: {
  onClose: () => void;
  onPick: (camera: DiscoveredCamera) => void;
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
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<ErrorMessage | null>(null);

  // Until the real step exists (Task 32): the server confirms only an adoption that was tested.
  const [tested, setTested] = useState(false);
  useEffect(() => {
    let current = true;
    api.testAdoption(adoption.id).then(
      () => {
        if (current) setTested(true);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, adoption.id]);

  const describe = (token: string) => {
    const profile = adoption.profiles.find((candidate) => candidate.token === token);
    return profile ? `${profile.name} (${formatResolution(profile)})` : token;
  };

  function confirm() {
    setPending(true);
    setFailure(null);
    api.confirmAdoption(adoption.id).then(onConfirmed, (error: unknown) => {
      setPending(false);
      setFailure(describeError(error));
    });
  }

  return (
    <Modal title="Test streams" onClose={onClose}>
      <ul className={styles.profileList} aria-label="Assigned streams" style={{ margin: 0 }}>
        <li className={styles.profileRow}>
          <span>Main</span>
          <span>{describe(adoption.roles.mainProfileToken)}</span>
        </li>
        <li className={styles.profileRow}>
          <span>Sub</span>
          <span>{describe(adoption.roles.subProfileToken)}</span>
        </li>
      </ul>
      {/* Placeholder for the wizard's Test step. */}
      <p className={styles.note}>
        The stream test is not built yet. It will show a live preview, the codec, resolution,
        measured GOP and bitrate, and a storage estimate.
      </p>
      {failure && <Problem message={failure} />}
      <ModalActions>
        <Button block onClick={onBack} disabled={pending}>
          Back
        </Button>
        <Button variant="primary" block onClick={confirm} disabled={pending || !tested}>
          Start recording
        </Button>
      </ModalActions>
    </Modal>
  );
}
