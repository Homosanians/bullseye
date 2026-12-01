import { render, screen } from '@testing-library/react';
import i18next from 'i18next';
import { getI18n, I18nextProvider, setI18n } from 'react-i18next';
import { afterEach, describe, expect, test, vi } from 'vitest';
import { mockCatalogResponse } from '../api/mockI18n';
import { ApiContext } from '../api/context';
import type { ApiClient, Fetch } from '../api/client';
import { SignIn } from '../screens/SignIn';
import { catalogUrl } from './backend';
import { chooseLocale, PSEUDO_LOCALE } from './locale';
import { presetName } from '../screens/settings/retentionGrid';
import { startI18n } from './startI18n';

function renderSignIn(i18n: ReturnType<typeof startI18n>['i18n']) {
  return render(
    <I18nextProvider i18n={i18n}>
      <ApiContext value={{} as ApiClient}>
        <SignIn
          firstRun={false}
          version="0.0.0-dev"
          notice={null}
          onSignedIn={vi.fn()}
          onSetupDone={vi.fn()}
        />
      </ApiContext>
    </I18nextProvider>,
  );
}

describe('startI18n', () => {
  // Each start makes its instance react-i18next's current one: the next test starts from the tests' own.
  afterEach(() => {
    setI18n(i18next);
  });

  test('switches to the language over the API; English is bundled and never asked for', async () => {
    const { fetch, asked } = catalogFetch();
    const { i18n, switched } = startI18n({ fetch, locale: 'de' });
    await switched;
    expect(asked).toEqual([catalogUrl('de', 'core')]);
    expect(i18n.t('signIn.tooManyAttemptsSeconds', { seconds: 1 })).toBe(
      'Too many attempts. Try again in about 1 second.',
    );
    expect(i18n.t('signIn.tooManyAttemptsSeconds', { seconds: 30 })).toBe(
      'Too many attempts. Try again in about 30 seconds.',
    );
    // The box has no German and answered in English: the page says so, for a screen reader's voice.
    expect(document.documentElement.lang).toBe('en');
  });

  test('the page takes the language the server answered in', async () => {
    const fetch: Fetch = (input) =>
      Promise.resolve(
        new Response(JSON.stringify({ signIn: { title: 'Entrar' } }), {
          headers: { 'Content-Language': input.includes('/pt-BR/') ? 'pt' : 'en' },
        }),
      );
    const { i18n, switched } = startI18n({ fetch, locale: 'pt-BR' });
    await switched;
    expect(i18n.t('signIn.title')).toBe('Entrar');
    expect(document.documentElement.lang).toBe('pt');
  });

  test('the pseudo-locale is made from English, asked once, and the sign-in screen draws in it', async () => {
    const { fetch, asked } = catalogFetch();
    const { i18n, switched } = startI18n({ fetch, locale: PSEUDO_LOCALE });
    await switched;
    expect(asked).toEqual([catalogUrl('en', 'core')]);
    renderSignIn(i18n);
    expect(screen.getByRole('heading', { name: '[Šîîĝñ îîñ]' })).toBeInTheDocument();
    expect(screen.getByLabelText('[ÛÛšééŕñååɱéé]')).toBeInTheDocument();
    expect(i18n.t('signIn.tooManyAttemptsMinutes', { minutes: 3 })).toMatch(/^\[.*3 .*\]$/);
    expect(document.documentElement.lang).toBe(PSEUDO_LOCALE);
  });

  test('when every catalog request fails, the sign-in screen reads English and never a key', async () => {
    const fetch: Fetch = () => Promise.reject(new TypeError('Failed to fetch'));
    const { i18n, switched } = startI18n({ fetch, locale: 'fr' });
    await switched;
    const { container } = renderSignIn(i18n);
    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByLabelText('Username')).toBeInTheDocument();
    expect(container.textContent).not.toMatch(/signIn\./);
    expect(document.documentElement.lang).toBe('en');
  });

  test('a catalog that never answers leaves the app drawing English at once, and switches when it comes', async () => {
    let answer: (response: Response) => void = () => undefined;
    const fetch: Fetch = () =>
      new Promise<Response>((resolve) => {
        answer = resolve;
      });
    const { i18n, switched } = startI18n({ fetch, locale: 'pt' });
    renderSignIn(i18n);
    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();

    answer(
      new Response(JSON.stringify({ signIn: { title: 'Entrar' } }), {
        headers: { 'Content-Language': 'pt' },
      }),
    );
    await switched;
    expect(await screen.findByRole('heading', { name: 'Entrar' })).toBeInTheDocument();
  });

  test('words worked out outside a component come from the app instance, not an empty default', () => {
    // The app's instance is made with createInstance; a module that translates outside React (the
    // retention grid's model) reads react-i18next's current instance, which must be the app's.
    const { fetch } = catalogFetch();
    const { i18n } = startI18n({ fetch, locale: 'en' });
    try {
      expect(getI18n()).toBe(i18n);
      // A word only the app instance has reaches the model's words.
      i18n.addResource('en', 'core', 'retentionGrid.preset.standard', 'App instance');
      expect(presetName('standard')).toBe('App instance');
    } finally {
      setI18n(i18next);
    }
  });
});

/** The mock box's catalog route, and the URLs asked of it. */
function catalogFetch() {
  const asked: string[] = [];
  const fetch: Fetch = (input) => {
    asked.push(input);
    const answer = mockCatalogResponse(input.replace(/^api\/v1\//, ''));
    return Promise.resolve(answer ?? new Response(null, { status: 404 }));
  };
  return { fetch, asked };
}

describe('chooseLocale', () => {
  test('takes the browser’s first well-formed language, else English', () => {
    expect(chooseLocale({ search: '', languages: ['de-DE', 'en'], allowQuery: false })).toBe(
      'de-DE',
    );
    expect(chooseLocale({ search: '', languages: [], allowQuery: false })).toBe('en');
    expect(chooseLocale({ search: '', languages: ['../x'], allowQuery: false })).toBe('en');
  });

  test('takes ?lang= only in a development or mock build, the pseudo-locale included', () => {
    const search = `?lang=${PSEUDO_LOCALE}`;
    expect(chooseLocale({ search, languages: ['fr'], allowQuery: true })).toBe(PSEUDO_LOCALE);
    expect(chooseLocale({ search, languages: ['fr'], allowQuery: false })).toBe('fr');
    expect(chooseLocale({ search: '?lang=../../etc', languages: ['fr'], allowQuery: true })).toBe(
      'fr',
    );
  });
});
