import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ConfirmDialog } from './ConfirmDialog';

describe('ConfirmDialog', () => {
  it('calls confirm and cancel actions and closes on Escape', async () => {
    const onConfirm = vi.fn();
    const onCancel = vi.fn();
    const { rerender } = render(
      <ConfirmDialog
        open
        title="Cancel this run?"
        onConfirm={onConfirm}
        onCancel={onCancel}
      >
        The run will stop.
      </ConfirmDialog>,
    );

    expect(screen.getByRole('dialog')).toHaveTextContent('The run will stop.');
    await userEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(onConfirm).toHaveBeenCalledOnce();

    await userEvent.keyboard('{Escape}');
    expect(onCancel).toHaveBeenCalledOnce();

    rerender(
      <ConfirmDialog
        open={false}
        title="Cancel this run?"
        onConfirm={onConfirm}
        onCancel={onCancel}
      >
        The run will stop.
      </ConfirmDialog>,
    );
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('traps focus, keeps it in the dialog when busy, and restores it on close', async () => {
    const onCancel = vi.fn();
    const { rerender } = render(
      <>
        <button type="button">Open</button>
        <ConfirmDialog
          open={false}
          title="Cancel this run?"
          onConfirm={() => {}}
          onCancel={onCancel}
        >
          The run will stop.
        </ConfirmDialog>
      </>,
    );
    const opener = screen.getByRole('button', { name: 'Open' });
    opener.focus();

    rerender(
      <>
        <button type="button">Open</button>
        <ConfirmDialog
          open
          title="Cancel this run?"
          onConfirm={() => {}}
          onCancel={onCancel}
        >
          The run will stop.
        </ConfirmDialog>
      </>,
    );
    expect(screen.getByRole('button', { name: 'Confirm' })).toHaveFocus();
    await userEvent.tab();
    expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus();
    await userEvent.tab();
    expect(screen.getByRole('button', { name: 'Confirm' })).toHaveFocus();

    rerender(
      <>
        <button type="button">Open</button>
        <ConfirmDialog
          open
          busy
          title="Cancel this run?"
          onConfirm={() => {}}
          onCancel={onCancel}
        >
          The run will stop.
        </ConfirmDialog>
      </>,
    );
    expect(screen.getByRole('dialog')).toHaveFocus();
    await userEvent.tab();
    expect(screen.getByRole('dialog')).toHaveFocus();

    rerender(
      <>
        <button type="button">Open</button>
        <ConfirmDialog
          open={false}
          title="Cancel this run?"
          onConfirm={() => {}}
          onCancel={onCancel}
        >
          The run will stop.
        </ConfirmDialog>
      </>,
    );
    expect(opener).toHaveFocus();
  });
});
