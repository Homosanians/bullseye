import { Camera, Info } from 'lucide-react';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../../api/client';
import { useApi } from '../../../api/context';
import {
  ACCESS_TOKEN_NAME_MAX,
  type AccessToken,
  type AccessTokenCreated,
  type Device,
  type OldTokenStops,
} from '../../../api/types';
import { Button } from '../../../components/Button';
import { Callout } from '../../../components/Callout';
import { CheckboxTree, type CheckboxTreeItem } from '../../../components/CheckboxTree';
import { EmptyState } from '../../../components/EmptyState';
import { Group, Groups } from '../../../components/Grouping';
import { InfoTip } from '../../../components/InfoTip';
import { Modal, ModalActions } from '../../../components/Modal';
import { useSaveFailures } from '../../../components/saveFailure';
import { SavingFields } from '../../../components/SavingFields';
import { SegmentedControl } from '../../../components/SegmentedControl';
import { SettingNote } from '../../../components/SettingRow';
import { Skeleton, SkeletonGroup } from '../../../components/Skeleton';
import { TextInput } from '../../../components/TextInput';
import { describeError } from '../../errors';
import styles from './api.module.css';
import { ExpiryChoice } from './ExpiryChoice';
import { inOrder, type TokenDraft } from './tokenDraft';

const FAILURE = 'make';

/** Whether the page came over a connection others on the network can read. A browser counts this computer's own as safe. */
const isPlain = () => !((window.isSecureContext as boolean | undefined) ?? true);

/** What the token may do, each right that needs another under it. */
function RightsField({
  rights,
  onChange,
}: {
  rights: TokenDraft['rights'];
  onChange: (rights: TokenDraft['rights']) => void;
}) {
  const { t } = useTranslation('core');
  const item = (
    id: TokenDraft['rights'][number],
    label: string,
    info?: string,
    children?: CheckboxTreeItem[],
  ): CheckboxTreeItem => ({
    id,
    label,
    ...(info === undefined ? {} : { after: <InfoTip about={label}>{info}</InfoTip> }),
    ...(children === undefined ? {} : { children }),
  });
  return (
    <Group label={t('accessTokens.itMay')}>
      <CheckboxTree
        label={t('accessTokens.itMay')}
        tickParents
        items={[
          item('read', t('accessTokens.read'), t('accessTokens.readInfo'), [
            item('images', t('accessTokens.images'), t('accessTokens.imagesInfo')),
            item('names', t('accessTokens.names'), t('accessTokens.namesInfo')),
          ]),
          item('see_mode', t('accessTokens.seeMode'), undefined, [
            item('switch_mode', t('accessTokens.switchMode')),
          ]),
        ]}
        checked={new Set<string>(rights)}
        onChange={(next) => {
          onChange(inOrder(next));
        }}
      />
    </Group>
  );
}

/** Which cameras a token that reads may read: all, later ones too, or the ones ticked. */
function CamerasField({
  chosen,
  ticked,
  onChange,
  devices,
  failure,
  onRead,
}: {
  /** The cameras the token would read; null is all. */
  chosen: string[] | null;
  /** What is ticked in the list, also while it is not shown. */
  ticked: string[];
  onChange: (cameras: string[] | null) => void;
  devices: readonly Device[] | null;
  failure: string | null;
  /** Reads the cameras again. */
  onRead: () => void;
}) {
  const { t } = useTranslation('core');
  const label = t('accessTokens.cameras');
  let list: ReactNode = null;
  if (devices === null) {
    list = (
      <SkeletonGroup label={label}>
        <Skeleton shape="line" width="60%" />
      </SkeletonGroup>
    );
  } else if (failure !== null) {
    list = (
      <Callout
        tone="danger"
        action={
          <Button variant="link" onClick={onRead}>
            {t('accessTokens.tryAgain')}
          </Button>
        }
      >
        {failure}
      </Callout>
    );
  } else if (devices.length === 0) {
    list = (
      <EmptyState compact icon={Camera}>
        {t('accessTokens.noCameras')}
      </EmptyState>
    );
  } else {
    list = (
      <div className={styles.cameras}>
        <CheckboxTree
          label={label}
          items={devices.map((device) => ({ id: device.id, label: device.name }))}
          checked={new Set(ticked)}
          onChange={(next) => {
            onChange([...next]);
          }}
        />
      </div>
    );
  }
  return (
    <Group label={label} info={<InfoTip about={label}>{t('accessTokens.camerasInfo')}</InfoTip>}>
      <SegmentedControl<'all' | 'chosen'>
        label={label}
        fill
        value={chosen === null ? 'all' : 'chosen'}
        onChange={(mode) => {
          onChange(mode === 'all' ? null : ticked);
        }}
        options={[
          { value: 'all', label: t('accessTokens.all') },
          { value: 'chosen', label: t('accessTokens.chosen') },
        ]}
      />
      {chosen !== null && list}
    </Group>
  );
}

/**
 * New token, and Replace: the same form filled in with the token it takes the place of, and when that one stops. A refused name
 * is said at the name, any other refusal on the button. On success it gives way to the key's dialog.
 */
export function TokenForm({
  begin,
  replaces,
  linked,
  now,
  devices,
  devicesFailure,
  onReadDevices,
  onClose,
  onAsked,
  onMade,
  onFailed,
}: {
  begin: TokenDraft;
  /** The token whose place the new one takes; null for a token of its own. */
  replaces: AccessToken | null;
  /** A link filled it in: whoever wrote the link chose the name and the rights. */
  linked: boolean;
  now: number;
  /** The cameras to choose from; null while they are read. */
  devices: readonly Device[] | null;
  devicesFailure: string | null;
  onReadDevices: () => void;
  onClose: () => void;
  /** The server is asked for a token now; `onMade` or `onFailed` follows, also when the form is closed meanwhile. */
  onAsked: () => void;
  /** Also when the form was closed while it was being made: this answer is the only one with the key. */
  onMade: (created: AccessTokenCreated) => void;
  /** Refused, or the answer was lost: then there may be a token all the same. */
  onFailed: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [draft, setDraft] = useState(begin);
  const [stops, setStops] = useState<OldTokenStops>('in24Hours');
  const [nameError, setNameError] = useState<string | undefined>(undefined);
  const [busy, setBusy] = useState(false);
  // What was ticked is there again after a look at All, or at a token that does not read.
  const [ticked, setTicked] = useState<string[]>(begin.cameras ?? []);

  const change = (part: Partial<TokenDraft>) => {
    setDraft((was) => ({ ...was, ...part }));
  };
  const reads = draft.rights.includes('read');
  // A camera deleted since the old token was made is not in the list to be unticked, and the server refuses it.
  const cameras = !reads
    ? null
    : devices === null || devicesFailure !== null
      ? draft.cameras
      : (draft.cameras?.filter((id) => devices.some((device) => device.id === id)) ?? null);
  const ready = draft.name.trim() !== '' && draft.rights.length > 0 && cameras?.length !== 0;
  // One that is past its end has stopped already.
  const running =
    replaces !== null && (replaces.expires === null || Date.parse(replaces.expires) > now);
  const verb = replaces === null ? t('accessTokens.create') : t('accessTokens.replace');

  const make = () => {
    if (busy || !ready) return;
    setBusy(true);
    setNameError(undefined);
    failures.succeed(FAILURE);
    onAsked();
    const request = { ...draft, name: draft.name.trim(), cameras };
    const made =
      replaces === null
        ? api.createAccessToken(request)
        : api.replaceAccessToken(replaces.id, { ...request, oldStops: running ? stops : 'now' });
    made.then(onMade, (error: unknown) => {
      setBusy(false);
      onFailed();
      const errors = error instanceof ApiError ? (error.problem.errors ?? []) : [];
      const atName = errors.find((entry) => entry.path === 'name');
      if (atName) {
        setNameError(atName.message);
        return;
      }
      const said = describeError(error);
      failures.fail(FAILURE, verb, errors[0]?.message ?? said.detail ?? said.title);
    });
  };

  return (
    <Modal
      title={
        replaces === null
          ? t('accessTokens.new')
          : t('accessTokens.replaceTitle', { name: replaces.name })
      }
      onClose={onClose}
    >
      <form
        onSubmit={(event) => {
          event.preventDefault();
          make();
        }}
      >
        <SavingFields busy={busy}>
          <Groups>
            {isPlain() && <Callout tone="warning">{t('accessTokens.plainHttp')}</Callout>}
            {linked && <SettingNote icon={Info}>{t('accessTokens.byLink')}</SettingNote>}
            <TextInput
              label={t('accessTokens.name')}
              value={draft.name}
              maxLength={ACCESS_TOKEN_NAME_MAX}
              error={nameError}
              onChange={(event) => {
                change({ name: event.target.value });
                setNameError(undefined);
              }}
            />
            <RightsField
              rights={draft.rights}
              onChange={(rights) => {
                change({ rights });
              }}
            />
            {reads && (
              <CamerasField
                chosen={draft.cameras}
                ticked={ticked}
                onChange={(chosen) => {
                  if (chosen !== null) setTicked(chosen);
                  change({ cameras: chosen });
                }}
                devices={devices}
                failure={devicesFailure}
                onRead={onReadDevices}
              />
            )}
            <Group label={t('accessTokens.expires')}>
              <ExpiryChoice
                value={draft.expiresInDays}
                onChange={(expiresInDays) => {
                  change({ expiresInDays });
                }}
              />
            </Group>
            {running && (
              <Group label={t('accessTokens.oldStops')}>
                <SegmentedControl<OldTokenStops>
                  label={t('accessTokens.oldStops')}
                  fill
                  value={stops}
                  onChange={setStops}
                  options={[
                    { value: 'in24Hours', label: t('accessTokens.in24Hours') },
                    { value: 'now', label: t('accessTokens.now') },
                  ]}
                />
              </Group>
            )}
          </Groups>
        </SavingFields>
        <ModalActions>
          <Button block onClick={onClose}>
            {t('accessTokens.cancel')}
          </Button>
          <Button
            block
            type="submit"
            variant="primary"
            busy={busy}
            disabled={!ready}
            saveFailure={failures.of(FAILURE)}
          >
            {verb}
          </Button>
        </ModalActions>
        {failures.announcer}
      </form>
    </Modal>
  );
}
