import { render, screen } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { SignIn } from './SignIn';

afterEach(() => {
  vi.unstubAllGlobals();
});

function signIn() {
  render(
    <ApiContext value={createApiClient()}>
      <SignIn firstRun={false} notice={null} onSignedIn={() => {}} onSetupDone={() => {}} />
    </ApiContext>,
  );
}

test('over plain HTTP the sign-in says that the connection is not protected', () => {
  vi.stubGlobal('isSecureContext', false);
  signIn();
  expect(screen.getByText(/This connection is not protected/)).toBeInTheDocument();
});

test('over HTTPS the sign-in says nothing of it', () => {
  vi.stubGlobal('isSecureContext', true);
  signIn();
  expect(screen.queryByText(/not protected/)).toBeNull();
});
