import { KeyRound } from 'lucide-react';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { AccessToken } from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import buttonStyles from '../../components/Button.module.css';
import { Callout } from '../../components/Callout';
import { CellStack } from '../../components/CellStack';
import { CopyButton } from '../../components/CopyButton';
import { cx } from '../../components/cx';
import { EmptyState } from '../../components/EmptyState';
import { Group, Groups } from '../../components/Grouping';
import { SettingGroup } from '../../components/SettingRow';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { Table, type TableColumn } from '../../components/Table';
import { PHONE_QUERY, useMediaQuery, usePanelDocks } from '../../components/useMediaQuery';
import { formatClock, formatDate, useBoxFormat } from '../../time/boxTime';
import { useNow } from '../useNow';
import styles from './api/api.module.css';
import { TokenPanel } from './api/TokenPanel';
import { camerasShort, dayTitle, expiryNotice, rightsShort } from './api/tokenWords';
import settingsStyles from './settings.module.css';
import { useCameraNames } from './useCameraNames';

/** The docs' page for whoever writes the program. */
const DOCS_URL = 'https://homosanians.github.io/bullseye/api/';

/** Where programs call, as this page itself was reached: a server behind a path keeps its path. */
const integrationAddress = () => new URL('api/integration/v1', document.baseURI).href;

/** What a program needs to begin, beside its token: where to call, and how the calls look. */
function ForPrograms() {
  const { t } = useTranslation('core');
  const api = useApi();
  const address = useRef<HTMLElement>(null);
  const base = integrationAddress();
  const link = cx(buttonStyles.button, buttonStyles.link, settingsStyles.touchLink);
  return (
    <SettingGroup title={t('accessTokens.forPrograms')}>
      <Groups>
        <Group label={t('accessTokens.address')}>
          <div className={styles.line}>
            <code ref={address} className={styles.code}>
              {base}
            </code>
            <CopyButton text={base} target={address} aria-label={t('accessTokens.copyAddress')} />
          </div>
        </Group>
        <ActionLinks label={t('accessTokens.forPrograms')}>
          <a className={link} href={DOCS_URL} target="_blank" rel="noreferrer">
            {t('accessTokens.docs')}
          </a>
          <a className={link} href={api.accessTokensOpenApiUrl()} download>
            {t('accessTokens.openApi')}
          </a>
        </ActionLinks>
      </Groups>
    </SettingGroup>
  );
}

/**
 * Settings › API: the access tokens programs use Bullseye with, each opening its panel, and what a program needs to begin. For
 * administrators only; the section is not in anyone else's settings, and the server refuses the calls anyway.
 */
export function ApiSection({
  onDocked,
}: {
  /** Whether a panel stands beside the page now: the whole page then leaves its width free. */
  onDocked: (docked: boolean) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const phone = useMediaQuery(PHONE_QUERY);
  const docks = usePanelDocks();
  const now = useNow(30_000);
  useBoxFormat();
  const cameras = useCameraNames(true);
  const [tokens, setTokens] = useState<AccessToken[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [openId, setOpenId] = useState<string | null>(null);
  const title = t('accessTokens.title');

  // The latest read wins: an answer that comes after a newer one was asked for says what no longer holds.
  const latest = useRef(0);
  const read = useCallback(() => {
    const mine = ++latest.current;
    api.listAccessTokens().then(
      (listed) => {
        if (mine !== latest.current) return;
        setTokens(listed);
        setFailed(false);
      },
      () => {
        if (mine === latest.current) setFailed(true);
      },
    );
  }, [api]);
  useEffect(() => {
    read();
    return () => {
      latest.current += 1;
    };
  }, [read]);

  const open = tokens?.find((token) => token.id === openId) ?? null;
  const docked = open !== null && docks;
  useEffect(() => {
    onDocked(docked);
    return () => {
      onDocked(false);
    };
  }, [docked, onDocked]);

  /** A token's row as an action of this page left it, before any later read. */
  const put = (changed: AccessToken) => {
    latest.current += 1;
    setTokens((all) => all?.map((token) => (token.id === changed.id ? changed : token)) ?? null);
  };

  const columns: TableColumn<AccessToken>[] = [
    {
      key: 'name',
      header: t('accessTokens.name'),
      render: (token) => (
        <CellStack whole wholeDetail value={token.name} detail={rightsShort(t, token.rights)} />
      ),
    },
    {
      key: 'cameras',
      header: t('accessTokens.cameras'),
      width: 96,
      render: (token) => camerasShort(t, token),
    },
    {
      key: 'expires',
      header: t('accessTokens.expires'),
      width: phone ? 128 : 160,
      render: (token) => {
        const notice = expiryNotice(t, token.expires, now);
        return (
          <CellStack
            value={token.expires === null ? t('accessTokens.never') : formatDate(token.expires)}
            detail={
              notice && (
                <Badge variant="subtle" tone={notice.tone}>
                  {notice.words}
                </Badge>
              )
            }
          />
        );
      },
    },
    {
      key: 'used',
      header: t('accessTokens.lastUsed'),
      width: 120,
      render: (token) =>
        token.lastUsed === null ? (
          t('accessTokens.never')
        ) : (
          <CellStack
            value={dayTitle(t, token.lastUsed, now)}
            detail={formatClock(token.lastUsed)}
          />
        ),
    },
  ];
  // A phone's list says which token and until when; the rest is one press away, in its panel.
  const shown = phone
    ? columns.filter((column) => column.key === 'name' || column.key === 'expires')
    : columns;

  return (
    <>
      <SettingGroup title={title} info={t('accessTokens.info')}>
        {tokens === null && failed ? (
          <Callout
            tone="danger"
            action={
              <Button
                variant="link"
                onClick={() => {
                  setFailed(false);
                  read();
                }}
              >
                {t('accessTokens.tryAgain')}
              </Button>
            }
          >
            {t('accessTokens.unread')}
          </Callout>
        ) : tokens === null ? (
          <SkeletonGroup label={title}>
            <Skeleton shape="line" width="60%" />
          </SkeletonGroup>
        ) : tokens.length === 0 ? (
          <EmptyState icon={KeyRound} detail={t('accessTokens.noneDetail')}>
            {t('accessTokens.none')}
          </EmptyState>
        ) : (
          <Table
            label={title}
            columns={shown}
            rows={tokens}
            rowKey={(token) => token.id}
            selection={{
              columnKey: 'name',
              selectedKey: open?.id ?? null,
              onSelect: (id) => {
                setOpenId(id === openId ? null : id);
                // Its last use and its last refusal are why a panel is opened: as they are now.
                if (id !== openId) read();
              },
            }}
          />
        )}
      </SettingGroup>
      <ForPrograms />
      {open && (
        <TokenPanel
          key={open.id}
          token={open}
          now={now}
          cameras={cameras}
          docks={docks}
          onClose={() => {
            setOpenId(null);
          }}
          onChanged={put}
          onRevoked={(id) => {
            latest.current += 1;
            setOpenId(null);
            setTokens((all) => all?.filter((token) => token.id !== id) ?? null);
          }}
        />
      )}
    </>
  );
}
