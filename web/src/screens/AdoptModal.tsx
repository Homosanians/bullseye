import { Cctv, Eye, EyeOff, Plus, Radar } from 'lucide-react';
import {
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type SubmitEvent,
} from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import {
  PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED,
  PROBLEM_CAMERA_LOGIN_REFUSED,
  PROBLEM_CERTIFICATE_NOT_SHOWN,
  PROBLEM_CAMERA_UNREACHABLE,
  PROBLEM_VALIDATION,
  type Adoption,
  type CameraCertificate,
  type Device,
  type DiscoveredCamera,
  type ProblemDetails,
  type Scan,
  type ScanKind,
  type ScanNetworks,
  type StartScanRequest,
  type StreamRole,
  type StreamTest,
  type StreamTestResult,
} from '../api/types';
import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { EmptyState } from '../components/EmptyState';
import { LoadFailure } from '../components/LoadFailure';
import { ErrorBlock } from '../components/ErrorBlock';
import { Icon } from '../components/Icon';
import { InfoTip } from '../components/InfoTip';
import { Modal, ModalActions } from '../components/Modal';
import { Select } from '../components/Select';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { Status } from '../components/Status';
import { Group, Groups } from '../components/Grouping';
import { SavingFields } from '../components/SavingFields';
import { TextInput } from '../components/TextInput';
import inputStyles from '../components/TextInput.module.css';
import { codecWords } from '../video/codecs';
import {
  MACHINE_TEXT,
  PasswordGone,
  StreamLoginFields,
  type StreamLoginDraft,
} from './CameraLoginFields';
import { chooseNames, nameProblem } from './cameraName';
import { describeError, type ErrorMessage } from './errors';
import { formatProfile, formatResolution } from './format';
import { CertificateFacts } from './CertificateFacts';
import { ManyStep } from './AdoptMany';
import { LiveTile } from './LiveTile';
import { TuneStep } from './StreamTune';
import { PtzAdoptStep } from './ptz/PtzAdoptStep';
import {
  editableRanges,
  listAddresses,
  rangesProblem,
  SCAN_CONFIRM_ABOVE,
  scanTime,
  splitRanges,
} from './scanRanges';
import { takeLinkLogin } from './streamLogin';
import { AdoptProblem } from './AdoptProblem';
import { Problem } from './Problem';
import adoptStyles from './adopt.module.css';
import styles from './screens.module.css';

/**
 * The adoption wizard as one modal: find a camera (or
 * add one by its stream addresses), log in with its ONVIF credential, assign the main and sub
 * streams, then test them. Recording starts only from a test that passed.
 */
type Step =
  | { name: 'find' }
  | { name: 'login'; camera: DiscoveredCamera }
  // A camera over HTTPS whose certificate the box does not know yet.
  | { name: 'trust'; cameraId: string; certificate: CameraCertificate; changed: boolean }
  | { name: 'manual' }
  // Several found cameras adopted with one login.
  | { name: 'many'; cameras: DiscoveredCamera[]; names: Record<string, string> }
  | { name: 'roles'; adoption: Adoption; manual: boolean }
  // Optional: the streams' codec, resolution, frame rate and bitrate, as the camera offers them.
  | { name: 'tune'; adoption: Adoption }
  // `from` is where Back goes: a camera added by address with one stream has no roles to assign.
  | { name: 'test'; adoption: Adoption; from: 'roles' | 'manual'; manual: boolean }
  // Optional, after the camera is added: a camera that reports PTZ is offered its self-test.
  | { name: 'ptz'; device: Device };

export interface AdoptModalProps {
  onClose: () => void;
  onAdopted: (device: Device) => void;
  /**
   * Devices adopted together from the found list. The window stays open for the cameras that
   * failed; the page only adds the devices.
   */
  onAdoptedMany?: (devices: Device[]) => void;
}

/** How long the end of adding a camera waits to hear whether it has PTZ. */
const PTZ_OFFER_WAIT_MS = 5000;

export function AdoptModal({ onClose, onAdopted, onAdoptedMany }: AdoptModalProps) {
  const api = useApi();
  const [step, setStep] = useState<Step>({ name: 'find' });
  // The camera whose HTTPS certificate is being checked after it was picked: one at a time.
  const [checking, setChecking] = useState<string | null>(null);
  // The adoption that exists on the server and is not confirmed: the one to delete on leaving.
  const openAdoption = useRef<string | null>(null);
  // True once the modal is gone, for a login whose answer arrives after that.
  const closed = useRef(false);
  // Cameras that failed in a batch and are adopted one by one: the ones after the camera in the flow.
  const oneByOne = useRef<DiscoveredCamera[]>([]);
  // True while those are being adopted, also for the last of them.
  const fromBatch = useRef(false);
  // What was typed in the manual form, for coming back to it from the test. Never the password.
  const [manualDraft, setManualDraft] = useState<ManualDraft>(NO_DRAFT);
  // True when the form is shown again after a send: its password field is empty.
  const [passwordGone, setPasswordGone] = useState(false);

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

  /** A camera added: one that reports PTZ is offered its self-test before the window closes; any other closes it. */
  const offerPtz = (device: Device) => {
    const none = Symbol('no answer');
    const patience = new Promise<typeof none>((resolve) => {
      setTimeout(() => {
        resolve(none);
      }, PTZ_OFFER_WAIT_MS);
    });
    Promise.race([api.getPtzCapabilities(device.id), patience]).then(
      (caps) => {
        // The window was closed meanwhile: the camera is added all the same, and the page must hear of it.
        if (!closed.current && caps !== none && caps.hasPtz && caps.offer.selfTest) {
          setStep({ name: 'ptz', device });
        } else {
          onAdopted(device);
        }
      },
      () => {
        onAdopted(device);
      },
    );
  };

  // Back to the manual form: the adoption holds the camera's login and is forgotten; sending
  // the form makes a new one. The password is not in the draft, which the form says.
  function backToForm(adoptionId: string) {
    openAdoption.current = null;
    abandon(adoptionId);
    setPasswordGone(true);
    setStep({ name: 'manual' });
  }

  // The list again; cameras still waiting to be adopted one by one are forgotten.
  function goFind() {
    oneByOne.current = [];
    fromBatch.current = false;
    setStep({ name: 'find' });
  }

  // An HTTPS camera's certificate to check: shown before any login is sent to it.
  function toTrust(problem: TrustableProblem) {
    setStep({
      name: 'trust',
      cameraId: problem.cameraId,
      certificate: problem.certificate,
      changed: problem.changed === true,
    });
  }

  // A camera of the list, or the next of those adopted one by one.
  function pick(camera: DiscoveredCamera) {
    // A second pick while the first is checked would start a second probe.
    if (checking !== null) return;
    if (camera.secure !== true || camera.certificate) {
      setStep({ name: 'login', camera });
      return;
    }
    // An HTTPS camera found by discovery or a scan: its certificate is checked first,
    // so that it is shown to trust before a login is typed for the camera.
    setChecking(camera.id);
    api
      .probeCamera(
        camera.port == null
          ? { address: camera.address }
          : { address: camera.address, port: camera.port },
      )
      .then(
        (probed) => {
          if (closed.current) return;
          setChecking(null);
          setStep({ name: 'login', camera: probed });
        },
        (error: unknown) => {
          if (closed.current) return;
          setChecking(null);
          const certificate = trustable(error);
          // Anything else is said by the login step, whose adoption meets it again.
          if (certificate) toTrust(certificate);
          else setStep({ name: 'login', camera });
        },
      );
  }

  switch (step.name) {
    case 'find':
      return (
        <FindStep
          onClose={onClose}
          checking={checking}
          onPick={pick}
          onCertificate={toTrust}
          onMany={(selected, names) => {
            setStep({ name: 'many', cameras: selected, names });
          }}
          onManual={() => {
            setStep({ name: 'manual' });
          }}
        />
      );
    case 'many':
      return (
        <ManyStep
          cameras={step.cameras}
          names={step.names}
          onClose={onClose}
          onAdopted={(devices) => {
            onAdoptedMany?.(devices);
          }}
          onOneByOne={(failed) => {
            const [first, ...rest] = failed;
            if (!first) {
              goFind();
              return;
            }
            oneByOne.current = rest;
            fromBatch.current = true;
            pick(first);
          }}
        />
      );
    case 'manual':
      return (
        <ManualStep
          draft={manualDraft}
          passwordGone={passwordGone}
          onClose={onClose}
          onBack={() => {
            goFind();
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
                ? { name: 'test', adoption, from: 'manual', manual: true }
                : { name: 'roles', adoption, manual: true },
            );
          }}
        />
      );
    case 'login':
      return (
        <LoginStep
          camera={step.camera}
          onClose={onClose}
          onCertificate={toTrust}
          onLoggedIn={(adoption) => {
            // The modal was closed while the camera was still answering: the adoption
            // exists on the server all the same, with the credential, and nobody will use it.
            if (closed.current) {
              abandon(adoption.id);
              return;
            }
            openAdoption.current = adoption.id;
            setStep({ name: 'roles', adoption, manual: false });
          }}
        />
      );
    case 'trust':
      return (
        <TrustStep
          key={step.certificate.sha256}
          cameraId={step.cameraId}
          certificate={step.certificate}
          changed={step.changed}
          onClose={onClose}
          onBack={() => {
            goFind();
          }}
          onTrusted={(camera) => {
            setStep({ name: 'login', camera });
          }}
          onOther={toTrust}
        />
      );
    case 'roles':
      return (
        <RolesStep
          adoption={step.adoption}
          onClose={onClose}
          onBack={
            step.manual
              ? () => {
                  backToForm(step.adoption.id);
                }
              : undefined
          }
          onAssigned={(adoption) => {
            // A camera added by its stream addresses has no ONVIF to tune with.
            setStep(
              step.manual
                ? { name: 'test', adoption, from: 'roles', manual: step.manual }
                : { name: 'tune', adoption },
            );
          }}
        />
      );
    case 'tune':
      return (
        <TuneStep
          adoption={step.adoption}
          onClose={onClose}
          onSkip={() => {
            setStep({ name: 'test', adoption: step.adoption, from: 'roles', manual: false });
          }}
          onDone={() => {
            setStep({ name: 'test', adoption: step.adoption, from: 'roles', manual: false });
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
              setStep({ name: 'roles', adoption: step.adoption, manual: step.manual });
              return;
            }
            // Nothing to choose in between: the form again.
            backToForm(step.adoption.id);
          }}
          onConfirmed={(device) => {
            openAdoption.current = null;
            // Adopting a batch's failures one by one: on to the next of them, and back to the list after the last.
            if (onAdoptedMany && (oneByOne.current.length > 0 || fromBatch.current)) {
              onAdoptedMany([device]);
              const next = oneByOne.current.shift();
              if (next) pick(next);
              else {
                goFind();
              }
              return;
            }
            offerPtz(device);
          }}
        />
      );
    case 'ptz':
      return (
        <PtzAdoptStep
          device={step.device}
          onDone={() => {
            onAdopted(step.device);
          }}
        />
      );
  }
}

/** A refusal of a certificate the user may trust on first use, with what the box saw. */
type TrustableProblem = ProblemDetails & { cameraId: string; certificate: CameraCertificate };

/** The certificate refusal in `error`, when it is one the user may trust (Settings allow it). */
export function trustable(error: unknown): TrustableProblem | null {
  if (!(error instanceof ApiError)) return null;
  const { problem } = error;
  return problem.type === PROBLEM_CAMERA_CERTIFICATE_UNTRUSTED &&
    problem.canTrust === true &&
    problem.cameraId !== undefined &&
    problem.certificate
    ? { ...problem, cameraId: problem.cameraId, certificate: problem.certificate }
    : null;
}

/**
 * Trust on first use: the certificate the camera presented, to compare with the
 * fingerprint its own web page or label shows. Trusting it pins it: Bullseye then accepts only
 * this certificate from the camera, and only then is its login sent.
 */
function TrustStep({
  cameraId,
  certificate,
  changed,
  onClose,
  onBack,
  onTrusted,
  onOther,
}: {
  cameraId: string;
  certificate: CameraCertificate;
  changed: boolean;
  onClose: () => void;
  onBack: () => void;
  onTrusted: (camera: DiscoveredCamera) => void;
  /** The camera presents another certificate now: that one is shown instead. */
  onOther: (problem: TrustableProblem) => void;
}) {
  const api = useApi();
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<ErrorMessage | null>(null);

  function trust() {
    if (pending) return;
    setPending(true);
    setFailure(null);
    api
      .trustCameraCertificate(cameraId, { sha256: certificate.sha256 })
      .then(onTrusted, (error: unknown) => {
        setPending(false);
        if (error instanceof ApiError && error.problem.type === PROBLEM_CERTIFICATE_NOT_SHOWN) {
          const other = error.problem.certificate;
          if (other && other.sha256 !== certificate.sha256) {
            onOther({ ...error.problem, cameraId, certificate: other, changed: true });
            return;
          }
        }
        setFailure(describeError(error));
      });
  }

  return (
    <Modal title="Check the camera's certificate" onClose={onClose}>
      <p className={`${adoptStyles.intro} ${adoptStyles.textSm}`}>
        {changed
          ? 'The camera now presents another certificate than the one shown before. Check this one.'
          : 'The camera answers over HTTPS with a certificate this server does not know yet.'}{' '}
        Compare its fingerprint with the one the camera’s own web page or label shows. Once you
        trust it, Bullseye accepts only this certificate from the camera.
      </p>
      <CertificateFacts certificate={certificate} />
      {failure && <Problem message={failure} />}
      <ModalActions>
        <Button block onClick={onBack}>
          Back
        </Button>
        <Button variant="primary" block waiting={pending} onClick={trust}>
          Trust this certificate
        </Button>
      </ModalActions>
    </Modal>
  );
}

type Discovery =
  | { status: 'off' }
  | { status: 'looking' }
  | { status: 'failed'; error: unknown }
  | { status: 'done'; cameras: DiscoveredCamera[] };

/** How often a running scan is asked how far it is. */
export const SCAN_POLL_MS = 1000;

type ScanView =
  | { status: 'idle' }
  | { status: 'starting'; kind: ScanKind }
  | { status: 'running' | 'ended'; scan: Scan }
  | { status: 'failed'; error: unknown };

/** The rows of discovery's skeleton while it looks: about what a small network brings. */
const LOOKING_ROWS = 3;

/** What the find step says when multicast discovery found nothing. */
export const NO_MULTICAST =
  "Automatic discovery needs the server on the cameras' network (host networking on Linux). Scan your network instead.";

/** What the find step says when multicast discovery is switched off in Settings. */
export const MULTICAST_OFF =
  'Automatic discovery is off in Settings › Cameras › Finding cameras. Add a camera by its address, or scan your network.';

/** What the find step says when the network scan is on in Settings but there is no network to scan. */
export const NETWORK_SCAN_NO_RANGE =
  'The network scan is on in Settings › Cameras › Finding cameras, but there is no network to scan: this server cannot tell which one the cameras are on. Set one there, or add a camera by its address.';

/** What the scan section says when the box sees no LAN interface (a container on Docker's bridge). */
export const CONTAINER_HINT =
  'The server runs in a container and cannot see your network: give the network of the computer it runs on.';

/** Two found cameras are one when they have the same host and port. */
const sameCamera = (one: DiscoveredCamera, other: DiscoveredCamera) =>
  one.address.toLowerCase() === other.address.toLowerCase() &&
  (one.port ?? null) === (other.port ?? null);

/** The port typed into the port field: undefined for none, null when it is not a port. */
function typedPort(text: string): number | undefined | null {
  const trimmed = text.trim();
  if (trimmed === '') return undefined;
  if (!/^\d{1,5}$/.test(trimmed)) return null;
  const port = Number(trimmed);
  return port >= 1 && port <= 65535 ? port : null;
}

/** True when an address names a port of its own ("host:port", "[v6]:port"). */
const namesPort = (address: string) =>
  address.startsWith('[') ? /\]:\d*$/.test(address) : address.includes(':');

function scanWords(scan: Scan): string {
  if (scan.kind === 'network') {
    const found = scan.cameras.length;
    return `${scan.done.toLocaleString('en')} of ${scan.total.toLocaleString('en')} addresses checked, ${String(found)} ${found === 1 ? 'camera' : 'cameras'} found`;
  }
  const percent = scan.total > 0 ? Math.floor((scan.done / scan.total) * 100) : 0;
  return `${String(percent)} % of the camera's ports checked`;
}

function FindStep({
  onClose,
  checking,
  onPick,
  onCertificate,
  onMany,
  onManual,
}: {
  onClose: () => void;
  /** The id of the picked camera whose certificate is being checked, or null. */
  checking: string | null;
  onPick: (camera: DiscoveredCamera) => void;
  onCertificate: (problem: TrustableProblem) => void;
  /** The ticked cameras of the list, to adopt together. */
  onMany: (cameras: DiscoveredCamera[], names: Record<string, string>) => void;
  onManual: () => void;
}) {
  const api = useApi();
  const [discovery, setDiscovery] = useState<Discovery>({ status: 'looking' });
  const [address, setAddress] = useState('');
  const [port, setPort] = useState('');
  const [portError, setPortError] = useState<string | null>(null);
  const [probing, setProbing] = useState(false);
  const [probeError, setProbeError] = useState<unknown>(null);
  // The host a probe without a port found nothing at: the one a port scan is offered for.
  const [unanswered, setUnanswered] = useState<string | null>(null);
  const [scan, setScan] = useState<ScanView>({ status: 'idle' });
  const [networkOpen, setNetworkOpen] = useState(false);
  const [range, setRange] = useState('');
  const [networks, setNetworks] = useState<ScanNetworks | null>(null);
  // A scan of more than one /24 asks first: the summary, then "Edit ranges" if the user wants other ones.
  const [confirming, setConfirming] = useState<'summary' | 'edit' | null>(null);
  const [edited, setEdited] = useState('');
  const [editedProblem, setEditedProblem] = useState<string | null>(null);
  // The ids of the ticked cameras of the list.
  const [ticked, setTicked] = useState<ReadonlySet<string>>(new Set());
  // The names of the devices there are, and the names typed for the ticked cameras, by id.
  const [existing, setExisting] = useState<string[]>([]);
  const [typed, setTyped] = useState<Record<string, string>>({});
  // If the devices cannot be listed, no name is checked here and the server's refusal decides.
  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (current) setExisting(devices.map((device) => device.name));
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api]);
  const list = useRef<HTMLUListElement>(null);
  const addressField = useRef<HTMLInputElement>(null);
  // True while a scan this step started runs: leaving cancels it.
  const ownScan = useRef(false);
  // False once the step is gone, for a scan whose start is answered after that.
  const alive = useRef(true);

  // The cameras found on the network again, after the box could not be reached.
  const retryDiscovery = () => {
    setDiscovery({ status: 'looking' });
    api.listDiscoveredCameras().then(
      (cameras) => {
        if (alive.current) setDiscovery({ status: 'done', cameras });
      },
      (error: unknown) => {
        if (alive.current) setDiscovery({ status: 'failed', error });
      },
    );
  };

  // Settings › Finding cameras first: multicast discovery only when it is on, and
  // the network scan at once when that is on. The range offered is the one set there, else the
  // box's address from its settings, or its own network.
  useEffect(() => {
    let current = true;
    const discover = () => {
      api.listDiscoveredCameras().then(
        (cameras) => {
          if (current) setDiscovery({ status: 'done', cameras });
        },
        (error: unknown) => {
          if (current) setDiscovery({ status: 'failed', error });
        },
      );
    };
    api.getScanNetworks().then(
      (known) => {
        if (!current) return;
        setNetworks(known);
        // The range set in Settings, else the network the box is on; the first of its own
        // networks when it sees a LAN interface and nothing was suggested.
        const offered = known.suggested ?? (known.inContainer ? '' : (known.networks[0] ?? ''));
        setRange((typed) => (typed === '' ? offered : typed));
        if (known.multicast === false) setDiscovery({ status: 'off' });
        else discover();
        if (known.scanOnOpen === true && known.suggested) {
          setNetworkOpen(true);
          requestScan(known.suggested);
        }
      },
      () => {
        // Not known: multicast is on by default.
        if (current) discover();
      },
    );
    return () => {
      current = false;
    };
    // Once, when the step opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api]);

  // A running scan is asked how far it is, once a second, until it ends.
  const scanning = scan.status === 'running';
  useEffect(() => {
    if (!scanning) return;
    let current = true;
    const timer = setTimeout(() => {
      api.getScan().then(
        (now) => {
          if (!current) return;
          if (now === null) {
            ownScan.current = false;
            setScan({ status: 'idle' });
            return;
          }
          if (now.state !== 'running') ownScan.current = false;
          setScan({ status: now.state === 'running' ? 'running' : 'ended', scan: now });
        },
        (error: unknown) => {
          if (current) setScan({ status: 'failed', error });
        },
      );
    }, SCAN_POLL_MS);
    return () => {
      current = false;
      clearTimeout(timer);
    };
  }, [api, scan, scanning]);

  // Leaving the step cancels the scan it started; nobody would see what it finds.
  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      if (ownScan.current) {
        ownScan.current = false;
        api.cancelScan().catch(() => undefined);
      }
    };
  }, [api]);

  // The dialog opens before the list exists, with the focus on the dialog itself.
  // When discovery ends, the focus goes to the first camera, or to the address field
  // when there is none. A user who has already moved on is left alone.
  useLayoutEffect(() => {
    if (discovery.status === 'looking') return;
    if (document.activeElement?.getAttribute('role') !== 'dialog') return;
    (list.current?.querySelector('button') ?? addressField.current)?.focus();
  }, [discovery.status]);

  function probe(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const wanted = address.trim();
    if (wanted === '' || probing) return;
    const given = typedPort(port);
    if (given === null) {
      setPortError('Give a port from 1 to 65535, or leave it empty.');
      return;
    }
    setPortError(null);
    setProbing(true);
    setProbeError(null);
    setUnanswered(null);
    api
      .probeCamera(given === undefined ? { address: wanted } : { address: wanted, port: given })
      .then(onPick, (error: unknown) => {
        setProbing(false);
        const certificate = trustable(error);
        if (certificate) {
          onCertificate(certificate);
          return;
        }
        setProbeError(error);
        // Nothing answered on the usual ports: every port of the camera can be tried.
        if (
          given === undefined &&
          !namesPort(wanted) &&
          error instanceof ApiError &&
          error.problem.type === PROBLEM_CAMERA_UNREACHABLE
        ) {
          setUnanswered(wanted);
        }
      });
  }

  function startScan(request: StartScanRequest) {
    if (scan.status === 'running' || scan.status === 'starting') return;
    setScan({ status: 'starting', kind: request.kind });
    api.startScan(request).then(
      (started) => {
        if (!alive.current) {
          // The window closed while the scan was starting: nobody will see it, so it is stopped.
          if (started.state === 'running') api.cancelScan().catch(() => undefined);
          return;
        }
        ownScan.current = started.state === 'running';
        setScan({ status: started.state === 'running' ? 'running' : 'ended', scan: started });
      },
      (error: unknown) => {
        setScan({ status: 'failed', error });
      },
    );
  }

  /** "Scan my network": at once up to a /24, else after the user has seen what it covers. */
  function requestScan(text: string) {
    const addresses = listAddresses(text);
    if (addresses !== null && addresses > SCAN_CONFIRM_ABOVE) setConfirming('summary');
    else startScan({ kind: 'network', range: text });
  }

  function cancelScan() {
    api.cancelScan().catch(() => undefined);
  }

  const discovered = discovery.status === 'done' ? discovery.cameras : null;
  const scanned = scan.status === 'running' || scan.status === 'ended' ? scan.scan.cameras : [];
  const cameras =
    discovered === null
      ? scanned.length > 0
        ? scanned
        : null
      : [
          ...discovered,
          ...scanned.filter((found) => !discovered.some((known) => sameCamera(known, found))),
        ];
  const noneByMulticast = discovered?.length === 0;
  const networkShown = networkOpen || noneByMulticast || discovery.status === 'off';
  const busy = scan.status === 'running' || scan.status === 'starting';
  /** The next step comes with the answer: what is ticked or typed here meanwhile would go with this one. */
  const asking = probing || checking !== null;
  const picked = cameras?.filter((one) => ticked.has(one.id)) ?? [];
  const pickedCount = picked.length;
  // The name each ticked camera is stored under: what was typed, else the suggestion, which tells
  // cameras that would be named alike apart (" 2", " 3").
  const suggestions = chooseNames(
    picked.map((one) => one.name),
    existing,
  );
  const nameOf = (id: string) => {
    const index = picked.findIndex((one) => one.id === id);
    const camera = picked[index];
    return typed[id] ?? suggestions[index] ?? camera?.name ?? '';
  };
  const nameProblems = new Map(
    picked.map((one) => [
      one.id,
      nameProblem(nameOf(one.id), [
        ...existing,
        ...picked.filter((other) => other.id !== one.id).map((other) => nameOf(other.id)),
      ]),
    ]),
  );
  const namesWrong = [...nameProblems.values()].some((problem) => problem !== null);
  const foundHeading = useId();

  if (confirming !== null) {
    const addresses = listAddresses(range) ?? 0;
    const close = () => {
      setConfirming(null);
    };
    if (confirming === 'edit') {
      return (
        <Modal title="Edit ranges" onClose={close}>
          <form
            onSubmit={(event) => {
              event.preventDefault();
              const problem = rangesProblem(edited);
              setEditedProblem(problem);
              if (problem !== null) return;
              setConfirming(null);
              setRange(edited);
              startScan({ kind: 'network', range: edited });
            }}
          >
            <p className={`${adoptStyles.intro} ${adoptStyles.textSm}`}>
              Give the networks the cameras are on, separated by commas.
            </p>
            <TextInput
              label="Ranges to scan"
              labelAfter={
                <InfoTip about="the ranges to scan" placement="bottom" align="start">
                  Local networks such as 192.0.2.0/24, at most a /16 each and 65536 addresses
                  together. The first is this server’s own /24; the others hold cameras already
                  found or adopted.
                </InfoTip>
              }
              name="scan-ranges"
              autoComplete="off"
              {...MACHINE_TEXT}
              value={edited}
              error={editedProblem ?? undefined}
              onChange={(event) => {
                setEdited(event.target.value);
                setEditedProblem(null);
              }}
            />
            <ModalActions>
              <Button
                block
                onClick={() => {
                  setConfirming('summary');
                }}
              >
                Back
              </Button>
              <Button variant="primary" block type="submit">
                Scan
              </Button>
            </ModalActions>
          </form>
        </Modal>
      );
    }
    return (
      <Modal title="Scan this network?" onClose={close}>
        <p className={`${adoptStyles.intro} ${adoptStyles.textSm}`}>
          This covers {addresses.toLocaleString('en')} addresses, which takes up to{' '}
          {scanTime(addresses)}. Cameras appear as they are found, and the scan can be cancelled at
          any time.
        </p>
        <ul className={styles.manyList} aria-label="Ranges to scan">
          {splitRanges(range).map((one) => (
            <li key={one}>{one}</li>
          ))}
        </ul>
        <ModalActions>
          <Button block onClick={close}>
            Cancel
          </Button>
          <Button
            block
            onClick={() => {
              setEdited(editableRanges(networks?.networks ?? [], networks?.cameraNetworks ?? []));
              setEditedProblem(null);
              setConfirming('edit');
            }}
          >
            Edit ranges
          </Button>
          <Button
            variant="primary"
            block
            onClick={() => {
              setConfirming(null);
              startScan({ kind: 'network', range: range.trim() });
            }}
          >
            Scan all
          </Button>
        </ModalActions>
      </Modal>
    );
  }

  return (
    <Modal title="Add camera" onClose={onClose} initialFocus="dialog">
      {/* Said only once there is something to choose. */}
      {cameras && cameras.length > 0 && (
        <p className={`${adoptStyles.intro} ${adoptStyles.textSm}`}>
          Choose a camera found on your network to adopt it, or tick several to adopt them together.
        </p>
      )}
      {/* The heading names the place, never a result: an empty list under "Found" contradicts it. */}
      <section className={styles.wizardSection} aria-labelledby={foundHeading}>
        <h3 id={foundHeading} className={styles.wizardHeading}>
          On your network
        </h3>
        {/* A first load nobody started (it starts with the window): the rows' skeleton (README rule 24). */}
        {discovery.status === 'looking' && (
          <SkeletonGroup label="Cameras found">
            {Array.from({ length: LOOKING_ROWS }, (_, index) => (
              <div key={index} className={adoptStyles.cameraBoneRow}>
                <Skeleton width="10em" />
                <Skeleton width="7em" />
              </div>
            ))}
          </SkeletonGroup>
        )}
        {discovery.status === 'failed' && (
          // A box that is away is the connection state, in the dialog's own room; a real
          // error stays the ErrorBlock.
          <LoadFailure inline error={discovery.error} onRetry={retryDiscovery}>
            <Problem message={describeError(discovery.error)} />
          </LoadFailure>
        )}
        {cameras?.length === 0 && <EmptyState icon={Cctv}>No new cameras found</EmptyState>}
        {noneByMulticast && (
          <p className={`${adoptStyles.wizardNote} ${adoptStyles.textSm}`}>{NO_MULTICAST}</p>
        )}
        {discovery.status === 'off' && (
          <p className={`${adoptStyles.wizardNote} ${adoptStyles.textSm}`}>{MULTICAST_OFF}</p>
        )}
        {networks?.networkScan === true && !networks.suggested && (
          <p className={`${adoptStyles.wizardNote} ${adoptStyles.textSm}`}>
            {NETWORK_SCAN_NO_RANGE}
          </p>
        )}
        {cameras && cameras.length > 0 && (
          <>
            <div className={styles.selectAll}>
              <SavingFields busy={asking}>
                <Checkbox
                  label="Select all"
                  checked={pickedCount === cameras.length}
                  indeterminate={pickedCount > 0 && pickedCount < cameras.length}
                  onChange={(event) => {
                    setTicked(
                      event.target.checked ? new Set(cameras.map((one) => one.id)) : new Set(),
                    );
                  }}
                />
              </SavingFields>
            </div>
            <ul ref={list} className={adoptStyles.cameraList} aria-label="Cameras found">
              {cameras.map((camera) => (
                <li key={camera.id} className={adoptStyles.cameraItem}>
                  <SavingFields busy={asking}>
                    <Checkbox
                      label={<span className="sr-only">Select {camera.name}</span>}
                      checked={ticked.has(camera.id)}
                      onChange={(event) => {
                        setTicked((was) => {
                          const next = new Set(was);
                          if (event.target.checked) next.add(camera.id);
                          else next.delete(camera.id);
                          return next;
                        });
                      }}
                    />
                  </SavingFields>
                  {/* The wait of a certificate's check is on the row it started from (README rule 24). */}
                  {/* eslint-disable-next-line bullseye/saving-fields -- Only the ranges to scan stay open, and they stay in their field. */}
                  <Button
                    variant="text"
                    className={adoptStyles.cameraRow}
                    disabled={checking !== null && checking !== camera.id}
                    waiting={checking === camera.id}
                    onClick={() => {
                      onPick(camera);
                    }}
                  >
                    <Icon icon={Cctv} />
                    {camera.name}
                    <span className={adoptStyles.cameraRowEnd}>
                      {camera.port != null && camera.port !== 80
                        ? `${camera.address}:${String(camera.port)}`
                        : camera.address}
                    </span>
                  </Button>
                  {ticked.has(camera.id) && (
                    <div className={adoptStyles.cameraItemName}>
                      <SavingFields busy={asking}>
                        <TextInput
                          label={`Name for ${camera.name}`}
                          hideLabel
                          name={`camera-name-${camera.id}`}
                          autoComplete="off"
                          {...MACHINE_TEXT}
                          value={nameOf(camera.id)}
                          error={nameProblems.get(camera.id) ?? undefined}
                          onChange={(event) => {
                            setTyped((was) => ({ ...was, [camera.id]: event.target.value }));
                          }}
                        />
                      </SavingFields>
                    </div>
                  )}
                </li>
              ))}
            </ul>
            {pickedCount > 0 && (
              <div className={styles.manyBar}>
                <Button
                  variant="primary"
                  block
                  disabled={asking || namesWrong}
                  onClick={() => {
                    onMany(
                      picked,
                      Object.fromEntries(picked.map((one) => [one.id, nameOf(one.id).trim()])),
                    );
                  }}
                >
                  {`Adopt ${String(pickedCount)} ${pickedCount === 1 ? 'camera' : 'cameras'}`}
                </Button>
              </div>
            )}
          </>
        )}
      </section>

      {/* Discovery is multicast and stops at the subnet (and at a container's bridge); an address reaches further. */}
      {/* The field's label names this part: a "By address" heading over it said it twice. */}
      <section className={styles.wizardSection}>
        <form className={adoptStyles.addByAddress} onSubmit={probe}>
          <SavingFields busy={asking}>
            <TextInput
              ref={addressField}
              label="Add by address"
              labelAfter={
                <InfoTip about="the camera address" placement="bottom" align="start">
                  A port may be given here or as address:port. Without one, the usual ONVIF ports
                  are tried.
                </InfoTip>
              }
              name="camera-address"
              className={adoptStyles.addressField}
              placeholder="IP address or host name"
              autoComplete="off"
              {...MACHINE_TEXT}
              value={address}
              onChange={(event) => {
                setAddress(event.target.value);
              }}
            />
            <TextInput
              label="Port (optional)"
              name="camera-port"
              className={adoptStyles.portField}
              inputMode="numeric"
              autoComplete="off"
              {...MACHINE_TEXT}
              value={port}
              error={portError ?? undefined}
              onChange={(event) => {
                setPort(event.target.value);
                setPortError(null);
              }}
            />
          </SavingFields>
          <Button
            type="submit"
            className={adoptStyles.findButton}
            disabled={address.trim() === ''}
            waiting={probing}
          >
            Find
          </Button>
        </form>
        {probeError !== null && <Problem message={describeError(probeError)} />}
        {unanswered !== null && !busy && (
          <div className={adoptStyles.scanOffer}>
            <Button
              onClick={() => {
                startScan({ kind: 'ports', address: unanswered });
              }}
            >
              Scan this camera’s ports
            </Button>
            <span className={`${adoptStyles.wizardHint} ${adoptStyles.textSm}`}>
              Tries every port of the camera. Takes up to about 2 minutes.
            </span>
          </div>
        )}
      </section>

      {/* Two small actions, not sections: the scan's form, progress and result open under them. */}
      <div className={adoptStyles.addOptions}>
        {!networkShown && (
          <Button
            variant="link"
            className={adoptStyles.addOption}
            onClick={() => {
              setNetworkOpen(true);
            }}
          >
            <Icon icon={Radar} />
            Scan my network
          </Button>
        )}
        <Button variant="link" className={adoptStyles.addOption} onClick={onManual}>
          <Icon icon={Plus} />
          Add without ONVIF
        </Button>
      </div>
      <section className={styles.wizardSection} aria-label="Network scan">
        {networkShown && (
          <form
            className={adoptStyles.addByAddress}
            onSubmit={(event) => {
              event.preventDefault();
              if (range.trim() !== '') requestScan(range.trim());
            }}
          >
            <TextInput
              label="Network to scan"
              labelAfter={
                <InfoTip about="scanning" placement="bottom" align="start">
                  A local network such as 192.0.2.0/24, at most a /16. Several may be separated by
                  commas.
                </InfoTip>
              }
              name="scan-range"
              placeholder="192.0.2.0/24"
              autoComplete="off"
              {...MACHINE_TEXT}
              value={range}
              className={adoptStyles.addressField}
              onChange={(event) => {
                setRange(event.target.value);
              }}
            />
            <Button
              type="submit"
              disabled={range.trim() === '' || scan.status === 'running'}
              waiting={scan.status === 'starting'}
            >
              Scan my network
            </Button>
          </form>
        )}
        {networkShown && networks?.inContainer === true && (
          <p className={`${adoptStyles.wizardHint} ${adoptStyles.textSm}`}>{CONTAINER_HINT}</p>
        )}

        <Status className={styles.message}>
          {scan.status === 'running'
            ? scanWords(scan.scan)
            : scan.status === 'ended'
              ? scan.scan.message
              : null}
        </Status>
        {scan.status === 'running' && (
          <div className={adoptStyles.scanOffer}>
            <progress
              className={adoptStyles.scanProgress}
              aria-label="Scan progress"
              value={scan.scan.done}
              max={Math.max(scan.scan.total, 1)}
            />
            <Button onClick={cancelScan}>Cancel scan</Button>
          </div>
        )}
        {scan.status === 'failed' && <Problem message={describeError(scan.error)} />}
      </section>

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
  onCertificate,
}: {
  camera: DiscoveredCamera;
  onClose: () => void;
  onLoggedIn: (adoption: Adoption) => void;
  onCertificate: (problem: TrustableProblem) => void;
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
  // The field was emptied by the send that failed; typing again takes the line away.
  const emptied = failure !== null && !hasPassword;
  const emptiedId = useId();
  const describedBy =
    [refused ? alertId : null, emptied ? emptiedId : null].filter((id) => id !== null).join(' ') ||
    undefined;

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
        // The certificate was refused before the login was sent: it is to be checked first.
        const certificate = trustable(error);
        if (certificate) {
          onCertificate(certificate);
          return;
        }
        setFailure(describeError(error));
        // The button that was pressed is disabled again (the field is empty), so the focus
        // would be lost: it goes to the field that has to be typed again.
        passwordField.current?.focus();
      });
  }

  return (
    <Modal title="New camera found" onClose={onClose}>
      <form onSubmit={submit}>
        <div className={adoptStyles.picture} aria-hidden="true" />
        <div className={adoptStyles.caption}>{camera.name}</div>
        <div className={`${adoptStyles.subCaption} ${adoptStyles.textSm}`}>
          {camera.model} at {camera.address}
        </div>
        {/*
          The camera's credential, not a login for this site. The names and the
          autocomplete values keep a password manager from filling in the user's own
          password, or from offering to save the camera's as the login for this address.
          They stay the same when the password is shown as text.
        */}
        <Groups className={adoptStyles.wizardBody}>
          <p className={`${adoptStyles.wizardText} ${adoptStyles.textSm}`}>
            Enter the ONVIF credential of the camera to complete the adoption.
          </p>
          <SavingFields busy={pending}>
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
            {/* The password and its note are one group. */}
            <Group>
              <TextInput
                ref={passwordField}
                label="Password"
                name="onvif-password"
                type={revealed ? 'text' : 'password'}
                autoComplete="new-password"
                {...MACHINE_TEXT}
                invalid={refused}
                aria-describedby={describedBy}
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
              {emptied && <PasswordGone id={emptiedId} />}
            </Group>
          </SavingFields>
        </Groups>
        {failure && <AdoptProblem id={alertId} message={failure} />}
        <ModalActions>
          <Button block onClick={onClose}>
            Cancel
          </Button>
          <Button variant="primary" block type="submit" disabled={!complete} waiting={pending}>
            Proceed
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

function RolesStep({
  adoption,
  onClose,
  onBack,
  onAssigned,
}: {
  adoption: Adoption;
  onClose: () => void;
  /** Only for a camera added by address: back to the form it came from. */
  onBack?: () => void;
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
        <p className={`${adoptStyles.intro} ${adoptStyles.textSm}`}>
          {adoption.camera.name} offers these stream profiles. The main stream is recorded and shown
          fullscreen; the sub stream is used in the grid and for detection.
        </p>
        <ul className={adoptStyles.profileList} aria-label="Stream profiles">
          {adoption.profiles.map((profile) => (
            <li key={profile.token} className={adoptStyles.profileRow}>
              <span>{profile.name}</span>
              <span>{formatProfile(profile)}</span>
            </li>
          ))}
        </ul>
        <SavingFields busy={pending}>
          <Groups>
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
          </Groups>
        </SavingFields>
        {failure && <Problem message={failure} />}
        <ModalActions>
          {onBack && (
            <Button block onClick={onBack} disabled={pending}>
              Back
            </Button>
          )}
          <Button block onClick={onClose}>
            Cancel
          </Button>
          <Button variant="primary" block type="submit" waiting={pending}>
            Continue
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

const megabits = (kbps: number) => `${(kbps / 1000).toFixed(1)} Mbit/s`;

/** A size of one GB or more: whole GB from 10, one decimal below, TB (one decimal) from 1000 GB. */
function size(bytes: number): string {
  if (Math.round(bytes / 1e9) >= 1000) return `${(bytes / 1e12).toFixed(1)} TB`;
  if (bytes >= 1e10) return `${Math.round(bytes / 1e9)} GB`;
  return `${(bytes / 1e9).toFixed(1)} GB`;
}

/** The storage a day takes, and the days the box keeps. `whose` is "both streams" or "the stream". */
function estimate(perDay: number, days: number, whose: string): string {
  const day = perDay < 1e9 ? 'Less than 1 GB' : `About ${size(perDay)}`;
  const total = perDay * days < 1e9 ? 'less than 1 GB' : size(perDay * days);
  return `${day} a day for ${whose}, ${total} for ${days} ${days === 1 ? 'day' : 'days'}.`;
}

function facts(stream: StreamTestResult): string {
  const picture = [
    stream.codec === null ? null : codecWords(stream.codec),
    stream.width === null || stream.height === null ? null : `${stream.width}×${stream.height}`,
    stream.frameRate === null ? null : `${Math.round(stream.frameRate)} fps`,
  ].filter((part) => part !== null);
  return picture.length > 0 ? picture.join(', ') : 'Connected';
}

function measured(stream: StreamTestResult): string {
  return [
    stream.gopSeconds === null
      ? 'Keyframe not measured'
      : `Keyframe every ${Number(stream.gopSeconds.toFixed(1))} s`,
    stream.bitrateKbps === null ? 'Bitrate not measured' : megabits(stream.bitrateKbps),
  ].join(', ');
}

const roleName = (stream: Pick<StreamTestResult, 'role'>) =>
  stream.role === 'main' ? 'Main' : 'Sub';

/** The days the box keeps footage, for the estimate, until the health answer says otherwise. */
const DEFAULT_DAYS = 30;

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
  const [days, setDays] = useState(DEFAULT_DAYS);
  // The name the camera is stored under: its own, or the suggestion when that is taken; the user may change it.
  const [name, setName] = useState(adoption.camera.name);
  const [taken, setTaken] = useState<string[]>([]);
  const nameTouched = useRef(false);
  // The stream the user picked for the preview; null until then.
  const [chosen, setChosen] = useState<StreamRole | null>(null);
  // The test in flight, by round: the effect that React runs twice in development, and a
  // second look at the same round, share one request instead of probing the camera twice.
  const running = useRef<{ round: number; answer: Promise<StreamTest> } | null>(null);
  const actions = useRef<HTMLDivElement>(null);
  const alert = useRef<HTMLDivElement>(null);
  const nameField = useRef<HTMLInputElement>(null);

  // The test runs when the step opens and again on "Test again". While it runs on the server,
  // the adoption's preview sockets deliver video, which is what the tile will show.
  useEffect(() => {
    let current = true;
    if (running.current?.round !== round) {
      running.current = { round, answer: api.testAdoption(adoption.id) };
    }
    running.current.answer.then(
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

  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (!current) return;
        const names = devices.map((device) => device.name);
        setTaken(names);
        if (!nameTouched.current) {
          setName(chooseNames([adoption.camera.name], names)[0] ?? adoption.camera.name);
        }
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, adoption.camera.name]);

  // The estimate is for the days the box keeps footage; 30 when that cannot be read.
  useEffect(() => {
    let current = true;
    api.getHealth().then(
      (health) => {
        const total = health.storage?.totalDays;
        if (current && total !== undefined && total >= 1) setDays(Math.round(total));
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api]);

  // When the answer is in, the focus goes where the user acts next: "Start recording" after a
  // pass, the explanation after a failure. A user who has moved to another control is left alone.
  useEffect(() => {
    if (testing) return;
    const active = document.activeElement;
    const free =
      active === null ||
      active === document.body ||
      active.getAttribute('role') === 'dialog' ||
      active.getAttribute('data-action') === 'test-again';
    if (!free) return;
    if (result?.passed === true) {
      actions.current?.querySelector<HTMLElement>('[data-action="start"]')?.focus();
    } else {
      alert.current?.focus();
    }
  }, [testing, result]);

  function testAgain() {
    setTesting(true);
    setResult(null);
    setFailure(null);
    setRound((was) => was + 1);
  }

  const nameError = nameProblem(name, taken);

  function confirm() {
    if (pending) return;
    if (nameError !== null) {
      nameField.current?.focus();
      return;
    }
    setPending(true);
    setFailure(null);
    const chosen = name.trim();
    // The camera's own name is the default: only another one is sent.
    const request = chosen === adoption.camera.name ? undefined : { name: chosen };
    api.confirmAdoption(adoption.id, request).then(onConfirmed, (error: unknown) => {
      setPending(false);
      setFailure(describeError(error));
    });
  }

  const streams = result?.streams ?? [];
  // A stream that connected and still has a problem (no keyframe in time) is named too.
  const broken = streams.filter((stream) => !stream.connected || stream.problem !== null);
  const unexplained = result !== null && !result.passed && broken.length === 0;
  const perDay = result?.storageBytesPerDay ?? null;
  const whose = streams.length > 1 ? 'both streams' : 'the stream';
  // The streams that delivered a picture can be previewed: the sub stream by default,
  // the main stream when the user picks it.
  const previewable = streams.filter((stream) => stream.connected).map((stream) => stream.role);
  let previewStream: StreamRole = 'main';
  if (chosen !== null && previewable.includes(chosen)) previewStream = chosen;
  else if (previewable.includes('sub')) previewStream = 'sub';

  let status: string | null = null;
  if (testing) {
    status = 'Connecting to both streams and measuring them. This takes up to twenty seconds.';
  } else if (result?.passed) {
    status = streams.length > 1 ? 'Both streams work.' : 'The stream works.';
  }

  let storage: string | null = null;
  if (perDay !== null) storage = estimate(perDay, days, whose);
  else if (result?.passed) storage = 'The storage cannot be estimated: a bitrate was not measured.';

  return (
    <Modal title="Test streams" onClose={onClose} initialFocus="dialog">
      {/* Two groups: what the test found, then the camera's name. */}
      <Groups className={adoptStyles.wizardBody}>
        <Group>
          <Status className={`${styles.message} ${adoptStyles.wizardStatus}`}>{status}</Status>
          {result?.passed === true && previewable.length > 0 && (
            // The tile plays the adoption's preview socket and says in its own words what it is
            // doing, also when this browser cannot play the camera's codec: that never stops the
            // wizard, and Start recording stays as the test left it.
            <div>
              <LiveTile
                deviceId={adoption.id}
                name={adoption.camera.name}
                stream={previewStream}
                url={api.previewUrl(adoption.id, previewStream)}
                streams={previewable}
                onStreamChange={setChosen}
                privacyMasks={[]}
              />
            </div>
          )}
          {result && (
            <table className={adoptStyles.factTable} aria-label="Measured streams">
              <thead className="sr-only">
                <tr>
                  <th scope="col">Stream</th>
                  <th scope="col">Measured</th>
                </tr>
              </thead>
              <tbody>
                {streams.map((stream) => (
                  <tr key={stream.role}>
                    <th scope="row">{roleName(stream)}</th>
                    <td>
                      <span className={adoptStyles.factLine}>
                        {stream.connected ? facts(stream) : 'Not connected'}
                      </span>
                      {stream.connected && (
                        <span className={adoptStyles.factLine}>{measured(stream)}</span>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          <Status className={`${adoptStyles.wizardNote} ${adoptStyles.textSm}`}>{storage}</Status>
          {streams.some((stream) => stream.gopSeconds !== null && stream.gopSeconds > 4) && (
            <p className={`${adoptStyles.wizardNote} ${adoptStyles.textSm}`}>
              A keyframe every few seconds makes a tile start more slowly. A shorter interval can be
              set in the camera.
            </p>
          )}
          {(broken.length > 0 || unexplained) && (
            <ErrorBlock
              ref={alert}
              title={unexplained ? 'The test did not pass' : 'Recording cannot start yet'}
              hints={
                unexplained
                  ? ['Try again. If it keeps failing, check the stream settings of the camera.']
                  : broken.map(
                      (stream) =>
                        `${roleName(stream)}: ${stream.problem ?? 'The stream did not connect.'}`,
                    )
              }
            />
          )}
        </Group>
        <SavingFields busy={pending}>
          <TextInput
            ref={nameField}
            label="Name"
            name="camera-name"
            autoComplete="off"
            {...MACHINE_TEXT}
            value={name}
            error={nameError ?? undefined}
            onChange={(event) => {
              nameTouched.current = true;
              setName(event.target.value);
            }}
          />
        </SavingFields>
        {failure && <Problem ref={alert} message={failure} />}
      </Groups>
      <div ref={actions}>
        <ModalActions>
          <Button block onClick={onBack} disabled={pending}>
            Back
          </Button>
          <Button data-action="test-again" block onClick={testAgain} disabled={testing || pending}>
            Test again
          </Button>
          <Button
            data-action="start"
            variant="primary"
            block
            onClick={confirm}
            disabled={testing || result?.passed !== true || nameError !== null}
            waiting={pending}
          >
            Start recording
          </Button>
        </ModalActions>
      </div>
    </Modal>
  );
}

/** What the manual form keeps when the user comes back to it. The password is never in it. */
interface ManualDraft extends StreamLoginDraft {
  name: string;
}

const NO_DRAFT: ManualDraft = { name: '', mainAddress: '', subAddress: '', username: '' };

/** The fields the server can refuse, in the order the page shows them. */
const MANUAL_FIELDS = ['name', 'mainAddress', 'subAddress'] as const;
type ManualField = (typeof MANUAL_FIELDS)[number];

function ManualStep({
  draft,
  passwordGone,
  onClose,
  onBack,
  onStarted,
}: {
  draft: ManualDraft;
  /** True when the form comes back after a send: the password field is empty, and says so. */
  passwordGone: boolean;
  onClose: () => void;
  onBack: () => void;
  onStarted: (adoption: Adoption, draft: ManualDraft) => void;
}) {
  const api = useApi();
  const [form, setForm] = useState(draft);
  const [errors, setErrors] = useState<Partial<Record<ManualField, string>>>({});
  const [failure, setFailure] = useState<ErrorMessage | null>(null);
  const [pending, setPending] = useState(false);
  const [emptied, setEmptied] = useState(passwordGone);
  // The camera's password lives in its input only: read when the form is sent, never in state.
  // It stays in the field when the server refused only what was typed in the fields, so that
  // the user fixes the address and sends again; any other end of a send empties it, and the
  // form says so.
  const password = useRef<HTMLInputElement>(null);
  const alert = useRef<HTMLDivElement>(null);
  const focusAlert = useRef(false);
  useEffect(() => {
    if (failure && focusAlert.current) alert.current?.focus();
    focusAlert.current = false;
  }, [failure]);
  const nameInput = useRef<HTMLInputElement>(null);
  const mainInput = useRef<HTMLInputElement>(null);
  const subInput = useRef<HTMLInputElement>(null);
  const userInput = useRef<HTMLInputElement>(null);
  const inputOf = { name: nameInput, mainAddress: mainInput, subAddress: subInput };
  const setField = (field: keyof ManualDraft, value: string) => {
    setForm((was) => ({ ...was, [field]: value }));
    // A complaint is about what was typed; typing again withdraws it.
    setErrors((was) => (field in was ? { ...was, [field]: undefined } : was));
  };
  const complete = form.name.trim() !== '' && form.mainAddress.trim() !== '';
  // Said once a login was taken out of a link and put into the login fields.
  const [loginNote, setLoginNote] = useState<string | null>(null);

  /**
   * Takes a login typed into a link out of it and into the login fields, as the server would.
   * A login that differs from one already in the fields is left for the server
   * to refuse. Answers the form with the link changed, for a send that follows at once.
   */
  function takeLoginOut(field: 'mainAddress' | 'subAddress', from: ManualDraft): ManualDraft {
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
    const taken = takeLoginOut('subAddress', takeLoginOut('mainAddress', form));
    const sent: ManualDraft = {
      name: taken.name.trim(),
      mainAddress: taken.mainAddress.trim(),
      subAddress: taken.subAddress.trim(),
      username: taken.username.trim(),
    };
    const forget = () => {
      if (password.current) password.current.value = '';
      setEmptied(true);
    };
    api
      .startManualAdoption({
        name: sent.name,
        mainAddress: sent.mainAddress,
        subAddress: sent.subAddress === '' ? null : sent.subAddress,
        username: sent.username,
        password: password.current?.value ?? '',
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
            const first = MANUAL_FIELDS.find((field) => found[field] !== undefined);
            if (rest.length > 0) setFailure({ title: error.problem.title, hints: rest });
            if (first) {
              // Refused before any camera was asked: the password stays for the next send.
              inputOf[first].current?.focus();
              return;
            }
          } else {
            setFailure(describeError(error));
          }
          forget();
          // The explanation gets the focus, once it is on the page.
          focusAlert.current = true;
        },
      );
  }

  return (
    <Modal title="Add by stream address" onClose={onClose}>
      <form onSubmit={submit} noValidate className={adoptStyles.fields}>
        <p className={`${adoptStyles.intro} ${adoptStyles.textSm}`}>
          For a camera without usable ONVIF. Give its RTSP addresses and its login. A login typed
          into a link is taken out of it and kept apart.
        </p>
        <SavingFields busy={pending}>
          <TextInput
            ref={nameInput}
            label="Name"
            name="camera-name"
            autoComplete="off"
            value={form.name}
            error={errors.name}
            onChange={(event) => {
              setField('name', event.target.value);
            }}
          />
          <StreamLoginFields
            value={form}
            onChange={setField}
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
        </SavingFields>
        <Status className={`${adoptStyles.wizardNote} ${adoptStyles.textSm}`}>{loginNote}</Status>
        {failure && <Problem ref={alert} message={failure} />}
        <ModalActions>
          <Button block onClick={onBack} disabled={pending}>
            Back
          </Button>
          <Button variant="primary" block type="submit" disabled={!complete} waiting={pending}>
            Continue
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
