import { useTranslation } from 'react-i18next';
import type { AccessTokenDays } from '../../../api/types';
import { SegmentedControl } from '../../../components/SegmentedControl';

const DAYS = { days30: 30, year: 365, never: null } as const satisfies Record<
  string,
  AccessTokenDays
>;
type Choice = keyof typeof DAYS;

/** How long a token works from now: the one choice of the form and of Extend. */
export function ExpiryChoice({
  value,
  onChange,
}: {
  value: AccessTokenDays;
  onChange: (days: AccessTokenDays) => void;
}) {
  const { t } = useTranslation('core');
  const chosen: Choice = value === null ? 'never' : value === 30 ? 'days30' : 'year';
  return (
    <SegmentedControl<Choice>
      label={t('accessTokens.expires')}
      fill
      value={chosen}
      onChange={(choice) => {
        onChange(DAYS[choice]);
      }}
      options={[
        { value: 'days30', label: t('accessTokens.days30') },
        { value: 'year', label: t('accessTokens.year') },
        { value: 'never', label: t('accessTokens.never') },
      ]}
    />
  );
}
