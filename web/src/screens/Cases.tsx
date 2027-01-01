import { ArrowRight, Plus } from 'lucide-react';
import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import { CASES_FEATURE, useFeatureAccess } from '../api/featureAccess';
import type { CaseSummary } from '../api/types';
import { StatusText } from '../components/ActionLinks';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { Modal, ModalActions } from '../components/Modal';
import { Table, type TableColumn } from '../components/Table';
import { TextInput } from '../components/TextInput';
import { PHONE_QUERY, useMediaQuery } from '../components/useMediaQuery';
import { navigate } from '../navigation';
import type { ScreenProps } from './areas';
import { CasePage } from './cases/CasePage';
import addToCaseStyles from './cases/addToCase.module.css';
import styles from './cases/cases.module.css';
import { describeError } from './errors';
import { LoadFailure } from '../components/LoadFailure';
import { SavingFields } from '../components/SavingFields';
import { formatLastEvent } from './format';
import { useCameraNames } from './settings/useCameraNames';
import { useNow } from './useNow';

function NewCaseDialog({ onClose }: { onClose: () => void }) {
  const api = useApi();
  const [title, setTitle] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function make() {
    if (title.trim() === '') {
      setError('Name the case.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const made = await api.createCase(title.trim());
      navigate(`#/cases/${encodeURIComponent(made.id)}`);
    } catch (failure) {
      setError(describeError(failure).title);
      setBusy(false);
    }
  }

  return (
    <Modal title="New case" onClose={onClose} compact>
      <form
        aria-label="New case"
        className={addToCaseStyles.addForm}
        onSubmit={(event) => {
          event.preventDefault();
          void make();
        }}
      >
        <SavingFields busy={busy}>
          <TextInput
            label="Title"
            value={title}
            maxLength={200}
            error={error ?? undefined}
            onChange={(event) => {
              setTitle(event.target.value);
            }}
          />
        </SavingFields>
        <ModalActions>
          <Button block onClick={onClose}>
            Cancel
          </Button>
          <Button block variant="primary" type="submit" busy={busy}>
            Create case
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

function EmptyState() {
  return (
    <div className={styles.emptyState}>
      <ol className={styles.steps} aria-label="How a case works">
        {['Add clips', 'Write notes', 'Share'].map((step, index) => (
          <li key={step} className={styles.step}>
            {index > 0 && <Icon icon={ArrowRight} size="sm" className={styles.arrow} />}
            <span className={styles.stepChip}>{step}</span>
          </li>
        ))}
      </ol>
      <p>
        Collect clips from the timeline into a case, note what each shows, and share or download it.
      </p>
    </div>
  );
}

/**
 * `#/cases`: the user's own cases (every case at Manage on cases, and for an administrator), newest
 * change first, and "New case"; `#/cases/<id>`: one case. The area is for users who may play back
 * and have the cases feature (permissions layer 1); the server shows each user only the cases they
 * reach, whatever the address says.
 */
export function Cases({ path }: ScreenProps) {
  const caseId = path.split('?')[0]?.split('/')[0] ?? '';
  if (caseId !== '') return <CasePage key={caseId} caseId={decodeURIComponent(caseId)} />;
  return <CaseList />;
}

function CaseList() {
  const api = useApi();
  const phone = useMediaQuery(PHONE_QUERY);
  const now = useNow(30_000);
  const names = useCameraNames(true);
  const [cases, setCases] = useState<CaseSummary[] | null>(null);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [making, setMaking] = useState(false);
  // Permissions layer 1: cases at view are the user's own, which they make; manage is every case.
  const caseAccess = useFeatureAccess(CASES_FEATURE);

  useEffect(() => {
    let alive = true;
    api.listCases().then(
      (list) => {
        if (!alive) return;
        setCases(list);
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure({ error });
      },
    );
    return () => {
      alive = false;
    };
  }, [api, attempt]);

  const cameras = (row: CaseSummary) =>
    row.cameraIds.map((id) => names.get(id) ?? id).join(', ') || 'None';
  const statusWord = (row: CaseSummary) => (
    <StatusText tone={row.status === 'open' ? 'success' : 'muted'}>
      {row.status === 'open' ? 'Open' : 'Closed'}
    </StatusText>
  );

  const columns: TableColumn<CaseSummary>[] = [
    {
      key: 'title',
      header: 'Title',
      render: (row) => <a href={`#/cases/${encodeURIComponent(row.id)}`}>{row.title}</a>,
    },
    { key: 'status', header: 'Status', render: statusWord },
    { key: 'clips', header: 'Clips', render: (row) => row.clipCount.toString() },
    { key: 'cameras', header: 'Cameras', render: cameras },
    { key: 'owner', header: 'Owner', render: (row) => row.ownerName },
    {
      key: 'changed',
      header: 'Last change',
      render: (row) => formatLastEvent(row.updatedAt, now),
    },
  ];

  return (
    <div className={styles.page}>
      {caseAccess.canView && (
        <div className={styles.listHead}>
          <Button
            variant="primary"
            onClick={() => {
              setMaking(true);
            }}
          >
            <Icon icon={Plus} size="sm" /> New case
          </Button>
        </div>
      )}
      {failure !== null && (
        <LoadFailure
          error={failure.error}
          onRetry={() => {
            setAttempt((count) => count + 1);
          }}
        >
          <p role="alert" className={`${styles.message} ${styles.messageError}`}>
            The cases could not be loaded. {describeError(failure.error).title}.
          </p>
        </LoadFailure>
      )}
      {cases !== null &&
        (cases.length === 0 ? (
          <EmptyState />
        ) : phone ? (
          <ul className={styles.cards} aria-label="Cases">
            {cases.map((row) => (
              <li key={row.id}>
                <a className={styles.card} href={`#/cases/${encodeURIComponent(row.id)}`}>
                  <span className={styles.cardTitle}>{row.title}</span>
                  <span className={styles.cardFacts}>
                    {statusWord(row)}, {row.clipCount.toString()}{' '}
                    {row.clipCount === 1 ? 'clip' : 'clips'}, {formatLastEvent(row.updatedAt, now)}
                  </span>
                </a>
              </li>
            ))}
          </ul>
        ) : (
          <Table label="Cases" columns={columns} rows={cases} rowKey={(row) => row.id} />
        ))}
      {making && (
        <NewCaseDialog
          onClose={() => {
            setMaking(false);
          }}
        />
      )}
    </div>
  );
}
