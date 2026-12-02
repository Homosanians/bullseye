import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { SOURCE_REPOSITORY_URL, sourceCodeUrl } from '../sourceCode';
import { SourceCode } from './SourceCode';

test('signed in, the link points at the running commit of the public repository', () => {
  render(<SourceCode version="0.0.0-lan+3f9c2a1d" />);

  expect(screen.getByRole('link', { name: 'Source code' })).toHaveAttribute(
    'href',
    `${SOURCE_REPOSITORY_URL}/tree/3f9c2a1d`,
  );
  expect(SOURCE_REPOSITORY_URL).toBe('https://github.com/Homosanians/bullseye');
});

test('before a sign-in the link points at the repository, with no commit', () => {
  render(<SourceCode />);

  expect(screen.getByRole('link', { name: 'Source code' })).toHaveAttribute(
    'href',
    SOURCE_REPOSITORY_URL,
  );
  expect(sourceCodeUrl(null)).toBe(SOURCE_REPOSITORY_URL);
});

test('a release is linked at its commit too, whatever its prerelease part', () => {
  expect(sourceCodeUrl('1.2.3+0123456789abcdef0123456789abcdef01234567')).toBe(
    `${SOURCE_REPOSITORY_URL}/tree/0123456789abcdef0123456789abcdef01234567`,
  );
  expect(sourceCodeUrl('1.2.3-rc.1+abc1234')).toBe(`${SOURCE_REPOSITORY_URL}/tree/abc1234`);
});

test('a signed-in dev build, with no commit, links to the main branch', () => {
  expect(sourceCodeUrl('0.0.0-dev')).toBe(`${SOURCE_REPOSITORY_URL}/tree/main`);
  expect(sourceCodeUrl('0.0.0-dev+unknown')).toBe(`${SOURCE_REPOSITORY_URL}/tree/main`);
});

test('the base of the link is a parameter, so a fork points at its own source', () => {
  expect(sourceCodeUrl('0.0.0-lan+abc1234', 'https://example.test/fork/')).toBe(
    'https://example.test/fork/tree/abc1234',
  );
  expect(sourceCodeUrl(null, 'https://example.test/fork/')).toBe('https://example.test/fork');
});

test('the licence is said next to the link, in the words of the LICENSE', () => {
  render(<SourceCode />);

  expect(screen.getByText('Licensed under AGPL-3.0-or-later')).toBeInTheDocument();
});
