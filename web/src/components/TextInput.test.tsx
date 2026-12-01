import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { SearchField } from './SearchField';
import { TextInput } from './TextInput';
import { cssClass } from '../test/cssClass';
import styles from './TextInput.module.css';

test('ties the visible label to the input', async () => {
  const user = userEvent.setup();
  render(<TextInput label="Username" />);

  await user.click(screen.getByText('Username'));

  expect(screen.getByRole('textbox', { name: 'Username' })).toHaveFocus();
});

test('keeps the name when the label is hidden', () => {
  render(<TextInput label="Rule name" hideLabel />);

  expect(screen.getByRole('textbox', { name: 'Rule name' })).toBeInTheDocument();
  expect(screen.getByText('Rule name')).toHaveClass('sr-only');
});

test('reports what is typed', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<TextInput label="Name" onChange={onChange} />);

  await user.tab();
  await user.keyboard('Gate');

  expect(screen.getByRole('textbox')).toHaveValue('Gate');
  expect(onChange).toHaveBeenCalledTimes(4);
});

test('renders the filled and the outline variant', () => {
  const { rerender } = render(<TextInput label="Name" />);
  const box = () => screen.getByRole('textbox').parentElement;
  expect(box()).toHaveClass(cssClass(styles, 'input'));
  expect(box()).not.toHaveClass(cssClass(styles, 'outline'));

  rerender(<TextInput label="Name" variant="outline" />);
  expect(box()).toHaveClass(cssClass(styles, 'outline'));
});

test('uses the compact label gap on request', () => {
  const { container } = render(<TextInput label="Receivers" compact />);

  expect(container.firstChild).toHaveClass(cssClass(styles, 'field'), cssClass(styles, 'compact'));
});

test('marks the input invalid and describes it with the error', () => {
  render(<TextInput label="Address" error="Enter a complete address" />);

  const input = screen.getByRole('textbox', { name: 'Address' });
  expect(input).toBeInvalid();
  expect(input).toHaveAccessibleDescription('Enter a complete address');
  expect(input.parentElement).toHaveClass(cssClass(styles, 'invalid'));
});

test('can be marked invalid when the explanation is elsewhere', () => {
  render(
    <>
      <TextInput label="Password" invalid aria-describedby="why" />
      <p id="why">The camera refused the login</p>
    </>,
  );

  const input = screen.getByLabelText('Password');
  expect(input).toBeInvalid();
  expect(input).toHaveAccessibleDescription('The camera refused the login');
  expect(input.parentElement).toHaveClass(cssClass(styles, 'invalid'));
});

test('hands out the input element', () => {
  let element: HTMLInputElement | null = null;
  render(
    <TextInput
      label="Address"
      ref={(input) => {
        element = input;
      }}
    />,
  );

  expect(element).toBe(screen.getByLabelText('Address'));
});

test('shows content after the text, such as the password switch', () => {
  render(
    <TextInput
      label="Password"
      type="password"
      trailing={<button type="button">Show password</button>}
    />,
  );

  expect(screen.getByLabelText('Password')).toHaveAttribute('type', 'password');
  expect(screen.getByRole('button', { name: 'Show password' })).toBeInTheDocument();
});

test('cannot be typed in when disabled', async () => {
  const user = userEvent.setup();
  render(<TextInput label="Name" disabled />);

  await user.type(screen.getByRole('textbox'), 'Gate');

  expect(screen.getByRole('textbox')).toBeDisabled();
  expect(screen.getByRole('textbox')).toHaveValue('');
});

test('the search field is a named search box with a placeholder', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<SearchField label="Search devices" onChange={onChange} />);

  const search = screen.getByRole('searchbox', { name: 'Search devices' });
  expect(search).toHaveAttribute('placeholder', 'Search');
  expect(search.parentElement).toHaveClass(cssClass(styles, 'input'), cssClass(styles, 'search'));

  await user.tab();
  expect(search).toHaveFocus();
  await user.keyboard('yard');
  expect(search).toHaveValue('yard');
  expect(onChange).toHaveBeenCalledTimes(4);
});
