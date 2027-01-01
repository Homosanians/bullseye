import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../../api/context';
import type { AccessToken, AccessTokenDays } from '../../../api/types';
import { Button } from '../../../components/Button';
import { Group } from '../../../components/Grouping';
import { Modal, ModalActions } from '../../../components/Modal';
import { useSaveFailures } from '../../../components/saveFailure';
import { SavingFields } from '../../../components/SavingFields';
import { SettingNote } from '../../../components/SettingRow';
import { formatDate } from '../../../time/boxTime';
import { describeError } from '../../errors';
import { ExpiryChoice } from './ExpiryChoice';

const DAY_MS = 86_400_000;
const FAILURE = 'extend';

/**
 * Another end for a token, counted from now: its program keeps the key it has. The new date is said before it is taken, for
 * "1 year" of a token with ten months left reads as if it were added to them.
 */
export function ExtendDialog({
  token,
  now,
  onClose,
  onExtended,
}: {
  token: AccessToken;
  now: number;
  onClose: () => void;
  onExtended: (token: AccessToken) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [days, setDays] = useState<AccessTokenDays>(365);
  const [busy, setBusy] = useState(false);

  const extend = () => {
    if (busy) return;
    setBusy(true);
    failures.succeed(FAILURE);
    api.extendAccessToken(token.id, days).then(onExtended, (error: unknown) => {
      setBusy(false);
      const said = describeError(error);
      failures.fail(FAILURE, t('accessTokens.extend'), said.detail ?? said.title);
    });
  };

  return (
    <Modal compact title={t('accessTokens.extendTitle', { name: token.name })} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault();
          extend();
        }}
      >
        <SavingFields busy={busy}>
          <Group>
            <ExpiryChoice value={days} onChange={setDays} />
            <SettingNote>
              {days === null
                ? t('accessTokens.newExpiryNever')
                : t('accessTokens.newExpiry', { date: formatDate(now + days * DAY_MS) })}
            </SettingNote>
          </Group>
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
            saveFailure={failures.of(FAILURE)}
          >
            {t('accessTokens.extend')}
          </Button>
        </ModalActions>
        {failures.announcer}
      </form>
    </Modal>
  );
}
