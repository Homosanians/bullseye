import { Cctv, Eye, EyeOff } from 'lucide-react';
import { useEffect, useState, type SubmitEvent } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import type { Adoption, Device, DiscoveredCamera, ProblemDetails } from '../api/types';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { Modal, ModalActions } from '../components/Modal';
import { Select } from '../components/Select';
import { TextInput } from '../components/TextInput';
import inputStyles from '../components/TextInput.module.css';
import { formatResolution } from './format';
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

const UNREACHABLE: ProblemDetails = {
  type: 'about:blank',
  title: 'The server could not be reached',
  status: 0,
};

function toProblem(error: unknown): ProblemDetails {
  return error instanceof ApiError ? error.problem : UNREACHABLE;
}

function Problem({ problem }: { problem: ProblemDetails }) {
  return (
    <div role="alert" className={`${styles.alert} ${styles.textSm}`}>
      <strong>{problem.title}</strong>
      {problem.detail && <div>{problem.detail}</div>}
      {problem.hints && problem.hints.length > 0 && (
        <ul>
          {problem.hints.map((hint) => (
            <li key={hint}>{hint}</li>
          ))}
        </ul>
      )}
    </div>
  );
}

export function AdoptModal({ onClose, onAdopted }: AdoptModalProps) {
  const [step, setStep] = useState<Step>({ name: 'find' });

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
          onConfirmed={onAdopted}
        />
      );
  }
}

function FindStep({
  onClose,
  onPick,
}: {
  onClose: () => void;
  onPick: (camera: DiscoveredCamera) => void;
}) {
  const api = useApi();
  const [cameras, setCameras] = useState<DiscoveredCamera[] | null>(null);
  const [problem, setProblem] = useState<ProblemDetails | null>(null);

  useEffect(() => {
    let current = true;
    api.listDiscoveredCameras().then(
      (found) => {
        if (current) setCameras(found);
      },
      (error: unknown) => {
        if (current) setProblem(toProblem(error));
      },
    );
    return () => {
      current = false;
    };
  }, [api]);

  return (
    <Modal title="Add camera" onClose={onClose}>
      <p className={`${styles.intro} ${styles.textSm}`}>
        Cameras found on your network that are not adopted yet. Choose one to adopt it.
      </p>
      {problem && <Problem problem={problem} />}
      {!problem && cameras === null && (
        <p role="status" className={styles.message}>
          Looking for cameras…
        </p>
      )}
      {cameras?.length === 0 && <p className={styles.message}>No new cameras were found.</p>}
      {cameras && cameras.length > 0 && (
        <ul className={styles.cameraList} aria-label="Cameras found">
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
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [revealed, setRevealed] = useState(false);
  const [pending, setPending] = useState(false);
  const [problem, setProblem] = useState<ProblemDetails | null>(null);
  const complete = username.trim() !== '' && password !== '';

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!complete || pending) return;
    setPending(true);
    setProblem(null);
    api
      .startAdoption({ cameraId: camera.id, username: username.trim(), password })
      .then(onLoggedIn, (error: unknown) => {
        setPending(false);
        setProblem(toProblem(error));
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
        <div className={styles.fields}>
          <TextInput
            label="Username"
            name="username"
            autoComplete="off"
            value={username}
            onChange={(event) => {
              setUsername(event.target.value);
            }}
          />
          <TextInput
            label="Password"
            name="password"
            type={revealed ? 'text' : 'password'}
            autoComplete="off"
            value={password}
            onChange={(event) => {
              setPassword(event.target.value);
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
        {problem && <Problem problem={problem} />}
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
  const [problem, setProblem] = useState<ProblemDetails | null>(null);

  const options = adoption.profiles.map((profile) => ({
    value: profile.token,
    label: `${profile.name} (${formatResolution(profile)})`,
  }));

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending) return;
    setPending(true);
    setProblem(null);
    api
      .assignRoles(adoption.id, { mainProfileToken: main, subProfileToken: sub })
      .then(onAssigned, (error: unknown) => {
        setPending(false);
        setProblem(toProblem(error));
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
              <span>
                {profile.codec}, {formatResolution(profile)}, {profile.frameRate} fps
              </span>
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
        {problem && <Problem problem={problem} />}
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
  const [problem, setProblem] = useState<ProblemDetails | null>(null);

  const describe = (token: string) => {
    const profile = adoption.profiles.find((candidate) => candidate.token === token);
    return profile ? `${profile.name} (${formatResolution(profile)})` : token;
  };

  function confirm() {
    setPending(true);
    setProblem(null);
    api.confirmAdoption(adoption.id).then(onConfirmed, (error: unknown) => {
      setPending(false);
      setProblem(toProblem(error));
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
      {problem && <Problem problem={problem} />}
      <ModalActions>
        <Button block onClick={onBack} disabled={pending}>
          Back
        </Button>
        <Button variant="primary" block onClick={confirm} disabled={pending}>
          Start recording
        </Button>
      </ModalActions>
    </Modal>
  );
}
