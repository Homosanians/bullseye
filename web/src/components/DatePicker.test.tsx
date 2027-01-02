import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useRef, useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { DatePicker, DatePickerPopover, type DatePickerProps } from './DatePicker';

const TODAY = '2026-10-13';

afterEach(() => {
  vi.unstubAllGlobals();
});

function picker(props: Partial<DatePickerProps> = {}) {
  const onPick = vi.fn();
  const onClear = vi.fn();
  const view = render(<DatePicker value={null} today={TODAY} onPick={onPick} {...props} />);
  return { ...view, onPick, onClear };
}

/** The button of a day, by the date it is for. */
const day = (name: string) => screen.getByRole('button', { name: new RegExp(`^${name}`) });

test('the grid shows the month, the weekdays from the locale’s first day, and six weeks', () => {
  picker();

  const grid = screen.getByRole('grid', { name: 'October 2026' });
  expect(
    within(grid)
      .getAllByRole('columnheader')
      .map((header) => header.textContent),
  ).toEqual(['Su', 'Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa']);
  expect(within(grid).getAllByRole('row')).toHaveLength(7);
  expect(within(grid).getAllByRole('gridcell')).toHaveLength(42);
});

test('a week can start on another day', () => {
  picker({ firstDay: 1 });

  expect(screen.getAllByRole('columnheader').map((header) => header.textContent)).toEqual([
    'Mo',
    'Tu',
    'We',
    'Th',
    'Fr',
    'Sa',
    'Su',
  ]);
  // October 1st is a Thursday: the fourth column.
  const first = day('Thursday, October 1, 2026');
  expect(first.closest('td')?.cellIndex).toBe(3);
});

test('a locale that starts its week on Monday does so', () => {
  picker({ locale: 'en-GB' });

  expect(screen.getAllByRole('columnheader')[0]).toHaveAttribute('abbr', 'Monday');
});

test('the days after today are disabled, today is outlined and the picked day is filled', () => {
  picker({ value: '2026-10-09' });

  expect(day('Wednesday, October 14, 2026')).toBeDisabled();
  expect(day('Saturday, October 31, 2026')).toBeDisabled();
  expect(day('Tuesday, October 13, 2026')).toBeEnabled();
  expect(day('Tuesday, October 13, 2026')).toHaveAttribute('data-today');
  expect(day('Tuesday, October 13, 2026')).toHaveAttribute('aria-current', 'date');
  expect(day('Friday, October 9, 2026')).toHaveAttribute('data-selected');
  expect(day('Friday, October 9, 2026').closest('td')).toHaveAttribute('aria-selected', 'true');
  expect(day('Thursday, October 8, 2026')).not.toHaveAttribute('data-selected');
});

test('the days of the neighbouring months are dimmed', () => {
  picker();

  expect(day('Sunday, September 27, 2026')).toHaveAttribute('data-outside');
  expect(day('Thursday, October 1, 2026')).not.toHaveAttribute('data-outside');
});

test('a day without footage is dimmed and can still be picked', async () => {
  const { onPick } = picker({ hasFootage: (value) => value >= '2026-10-05' });

  const empty = day('Friday, October 2, 2026');
  expect(empty).toHaveAttribute('data-empty');
  expect(empty).toBeEnabled();
  expect(day('Monday, October 5, 2026')).not.toHaveAttribute('data-empty');
  await userEvent.click(empty);
  expect(onPick).toHaveBeenCalledWith('2026-10-02');
});

test('picking a day gives the day', async () => {
  const { onPick } = picker();

  await userEvent.click(day('Monday, October 5, 2026'));

  expect(onPick).toHaveBeenCalledExactlyOnceWith('2026-10-05');
});

test('the month arrows move by a month, and next stops at the current month', async () => {
  picker();
  const next = screen.getByRole('button', { name: 'Next month' });
  const previous = screen.getByRole('button', { name: 'Previous month' });

  expect(next).toBeDisabled();
  await userEvent.click(previous);
  expect(screen.getByRole('grid', { name: 'September 2026' })).toBeInTheDocument();
  expect(next).toBeEnabled();
  await userEvent.click(next);
  expect(screen.getByRole('grid', { name: 'October 2026' })).toBeInTheDocument();
  expect(next).toBeDisabled();
  for (let count = 0; count < 10; count++) await userEvent.click(previous);
  expect(screen.getByRole('grid', { name: 'December 2025' })).toBeInTheDocument();
});

test('the month and year button opens a chooser of months, and a month shows its days', async () => {
  picker();

  const open = screen.getByRole('button', { name: 'October 2026, choose a month' });
  expect(open).toHaveAttribute('aria-expanded', 'false');
  await userEvent.click(open);

  expect(screen.queryByRole('grid')).not.toBeInTheDocument();
  const months = screen.getByRole('group', { name: 'Months of 2026' });
  expect(within(months).getAllByRole('button')).toHaveLength(12);
  // The months after this one are not to be chosen.
  expect(within(months).getByRole('button', { name: 'October 2026' })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
  expect(within(months).getByRole('button', { name: 'November 2026' })).toBeDisabled();
  expect(within(months).getByRole('button', { name: 'March 2026' })).toBeEnabled();

  await userEvent.click(within(months).getByRole('button', { name: 'March 2026' }));

  expect(screen.getByRole('grid', { name: 'March 2026' })).toBeInTheDocument();
  expect(screen.queryByRole('group', { name: /Months of/ })).not.toBeInTheDocument();
});

test('in the chooser the arrows move by a year, and next stops at this year', async () => {
  picker();
  await userEvent.click(screen.getByRole('button', { name: 'October 2026, choose a month' }));

  const next = screen.getByRole('button', { name: 'Next year' });
  expect(next).toBeDisabled();
  await userEvent.click(screen.getByRole('button', { name: 'Previous year' }));

  const months = screen.getByRole('group', { name: 'Months of 2025' });
  expect(within(months).getByRole('button', { name: 'December 2025' })).toBeEnabled();
  expect(next).toBeEnabled();
  await userEvent.click(within(months).getByRole('button', { name: 'December 2025' }));
  expect(screen.getByRole('grid', { name: 'December 2025' })).toBeInTheDocument();
});

test('Today picks today, and Clear is there only when it can be used', async () => {
  const onPick = vi.fn();
  const onClear = vi.fn();
  const view = render(<DatePicker value="2026-10-02" today={TODAY} onPick={onPick} />);

  expect(screen.queryByRole('button', { name: 'Clear' })).not.toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Today' }));
  expect(onPick).toHaveBeenCalledExactlyOnceWith(TODAY);

  view.rerender(<DatePicker value="2026-10-02" today={TODAY} onPick={onPick} onClear={onClear} />);
  await userEvent.click(screen.getByRole('button', { name: 'Clear' }));
  expect(onClear).toHaveBeenCalledOnce();
});

test('the focus starts on the picked day, and the Tab order has the one day', () => {
  picker({ value: '2026-10-09' });

  const days = screen.getAllByRole('button').filter((button) => button.dataset.date);
  expect(days.filter((button) => button.tabIndex === 0)).toEqual([day('Friday, October 9, 2026')]);
});

function focusDay(name: string) {
  day(name).focus();
  expect(day(name)).toHaveFocus();
}

test('the arrow keys move the focus by a day and by a week', async () => {
  picker({ value: '2026-10-07' });
  focusDay('Wednesday, October 7, 2026');

  await userEvent.keyboard('{ArrowRight}');
  expect(day('Thursday, October 8, 2026')).toHaveFocus();
  await userEvent.keyboard('{ArrowLeft}{ArrowLeft}');
  expect(day('Tuesday, October 6, 2026')).toHaveFocus();
  await userEvent.keyboard('{ArrowDown}');
  expect(day('Tuesday, October 13, 2026')).toHaveFocus();
  await userEvent.keyboard('{ArrowUp}{ArrowUp}');
  expect(day('Tuesday, September 29, 2026')).toHaveFocus();
  expect(screen.getByRole('grid', { name: 'September 2026' })).toBeInTheDocument();
});

test('the focus does not go past today', async () => {
  picker({ value: TODAY });
  focusDay('Tuesday, October 13, 2026');

  await userEvent.keyboard('{ArrowDown}');
  expect(day('Tuesday, October 13, 2026')).toHaveFocus();
  await userEvent.keyboard('{End}');
  expect(day('Tuesday, October 13, 2026')).toHaveFocus();
});

test('Page Up and Page Down move by a month', async () => {
  picker({ value: '2026-08-31' });
  focusDay('Monday, August 31, 2026');

  await userEvent.keyboard('{PageDown}');
  expect(day('Wednesday, September 30, 2026')).toHaveFocus();
  await userEvent.keyboard('{PageUp}{PageUp}');
  expect(day('Thursday, July 30, 2026')).toHaveFocus();
  expect(screen.getByRole('grid', { name: 'July 2026' })).toBeInTheDocument();
});

test('Home and End go to the ends of the week', async () => {
  picker({ value: '2026-10-07' });
  focusDay('Wednesday, October 7, 2026');

  await userEvent.keyboard('{Home}');
  expect(day('Sunday, October 4, 2026')).toHaveFocus();
  await userEvent.keyboard('{End}');
  expect(day('Saturday, October 10, 2026')).toHaveFocus();
});

test('Home and End follow a week that starts on Monday', async () => {
  picker({ value: '2026-10-07', firstDay: 1 });
  focusDay('Wednesday, October 7, 2026');

  await userEvent.keyboard('{Home}');
  expect(day('Monday, October 5, 2026')).toHaveFocus();
  await userEvent.keyboard('{End}');
  expect(day('Sunday, October 11, 2026')).toHaveFocus();
});

test('Enter and Space pick the day that has the focus', async () => {
  const { onPick } = picker({ value: '2026-10-07' });
  focusDay('Wednesday, October 7, 2026');

  await userEvent.keyboard('{ArrowLeft}{Enter}');
  expect(onPick).toHaveBeenLastCalledWith('2026-10-06');
  await userEvent.keyboard('{ArrowLeft} ');
  expect(onPick).toHaveBeenLastCalledWith('2026-10-05');
});

test('the days are named with their full dates', () => {
  picker();

  expect(day('Tuesday, October 13, 2026')).toHaveAccessibleName('Tuesday, October 13, 2026');
});

/** A button that opens the picker, as the scroller's does. */
function Host({ onPick }: { onPick: (day: string) => void }) {
  const button = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  return (
    <>
      <button
        ref={button}
        type="button"
        onClick={() => {
          setOpen(true);
        }}
      >
        Open
      </button>
      <p>Behind</p>
      {open && (
        <DatePickerPopover
          anchor={button}
          value={null}
          today={TODAY}
          onPick={(value) => {
            setOpen(false);
            onPick(value);
          }}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
    </>
  );
}

test('the popover itself can hold the focus, as every dialog does for a control that is off', async () => {
  render(<Host onPick={vi.fn()} />);
  await userEvent.click(screen.getByRole('button', { name: 'Open' }));
  const popover = screen.getByRole('dialog');
  popover.focus();
  expect(popover).toHaveFocus();
});

test('the popover takes the focus to the day, keeps it inside, and gives it back on Escape', async () => {
  render(<Host onPick={vi.fn()} />);
  const opener = screen.getByRole('button', { name: 'Open' });

  await userEvent.click(opener);

  const dialog = screen.getByRole('dialog', { name: 'Choose a day' });
  expect(day('Tuesday, October 13, 2026')).toHaveFocus();
  // The page behind is out of reach.
  expect(opener.parentElement).toHaveAttribute('inert');
  // Tab goes round inside the popover, never out of it.
  for (let count = 0; count < 30; count++) {
    await userEvent.tab();
    expect(dialog).toContainElement(document.activeElement as HTMLElement);
  }
  await userEvent.tab({ shift: true });
  expect(dialog).toContainElement(document.activeElement as HTMLElement);

  await userEvent.keyboard('{Escape}');

  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(opener).toHaveFocus();
});

test('a press outside the popover closes it, and the focus goes back', async () => {
  render(<Host onPick={vi.fn()} />);
  const opener = screen.getByRole('button', { name: 'Open' });
  await userEvent.click(opener);

  await userEvent.click(screen.getByTestId('popover-scrim'));

  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(opener).toHaveFocus();
});

test('picking a day in the popover closes it', async () => {
  const onPick = vi.fn();
  render(<Host onPick={onPick} />);
  await userEvent.click(screen.getByRole('button', { name: 'Open' }));

  await userEvent.click(day('Monday, October 5, 2026'));

  expect(onPick).toHaveBeenCalledExactlyOnceWith('2026-10-05');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('on a phone the picker is a bottom sheet', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: true,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  render(<Host onPick={vi.fn()} />);
  const opener = screen.getByRole('button', { name: 'Open' });

  await userEvent.click(opener);

  expect(screen.getByTestId('sheet-scrim')).toBeInTheDocument();
  expect(screen.getByRole('dialog', { name: 'Choose a day' })).toBeInTheDocument();
  expect(screen.queryByTestId('popover-scrim')).not.toBeInTheDocument();
  await userEvent.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(opener).toHaveFocus();
});

test('the weekday headers are two letters of the short name, and the full name of the day is kept', () => {
  picker({ locale: 'ja-JP' });

  // Japanese short names are one character; no two days share one.
  const initials = screen.getAllByRole('columnheader').map((header) => header.textContent);
  expect(new Set(initials).size).toBe(7);
  expect(initials[0]?.length).toBe(1);
});

async function openChooser() {
  await userEvent.click(screen.getByRole('button', { name: 'October 2026, choose a month' }));
  return screen.getByRole('group', { name: 'Months of 2026' });
}

test('the chooser opens with the current month focused, and only it is in the Tab order', async () => {
  picker();

  const months = await openChooser();

  expect(within(months).getByRole('button', { name: 'October 2026' })).toHaveFocus();
  const stops = within(months)
    .getAllByRole('button')
    .filter((button) => button.tabIndex === 0);
  expect(stops).toHaveLength(1);
});

test('in the chooser the arrows move by a month and by a row, and Home and End to the ends', async () => {
  picker();
  const months = await openChooser();
  const month = (name: string) => within(months).getByRole('button', { name });

  await userEvent.keyboard('{ArrowLeft}');
  expect(month('September 2026')).toHaveFocus();
  await userEvent.keyboard('{ArrowUp}');
  expect(month('June 2026')).toHaveFocus();
  await userEvent.keyboard('{ArrowDown}');
  expect(month('September 2026')).toHaveFocus();
  await userEvent.keyboard('{Home}');
  expect(month('January 2026')).toHaveFocus();
  await userEvent.keyboard('{ArrowLeft}{ArrowUp}');
  expect(month('January 2026')).toHaveFocus();
  // The end is the last month that can be chosen, and the arrows do not go past it.
  await userEvent.keyboard('{End}');
  expect(month('October 2026')).toHaveFocus();
  await userEvent.keyboard('{ArrowRight}{ArrowDown}');
  expect(month('October 2026')).toHaveFocus();
  await userEvent.keyboard('{Enter}');
  expect(screen.getByRole('grid', { name: 'October 2026' })).toBeInTheDocument();
});

test('a month chosen with the keyboard shows its days, and the focus is on a day', async () => {
  picker();
  await openChooser();

  await userEvent.keyboard('{ArrowUp}{ArrowUp}{Enter}');

  expect(screen.getByRole('grid', { name: 'April 2026' })).toBeInTheDocument();
  expect(document.activeElement).toHaveAttribute('data-date');
});

test('when Next month disables itself the focus goes to Previous month', async () => {
  picker();
  const next = screen.getByRole('button', { name: 'Next month' });
  await userEvent.click(screen.getByRole('button', { name: 'Previous month' }));
  await userEvent.click(next);

  expect(next).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Previous month' })).toHaveFocus();
});
