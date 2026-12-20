import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { DiagnosticFilterForm } from './DiagnosticFilterForm';
import {
  INITIAL_DIAGNOSTIC_FILTERS,
  type DiagnosticFilters,
} from './types';

describe('DiagnosticFilterForm', () => {
  it('renders filter controls and reports updates and actions', async () => {
    const onUpdateDraft = vi.fn(
      (_key: keyof DiagnosticFilters) => () => {},
    );
    const onApply = vi.fn();
    const onReset = vi.fn();
    const onRefresh = vi.fn();

    render(
      <DiagnosticFilterForm
        idPrefix="diagnostic"
        draft={{ ...INITIAL_DIAGNOSTIC_FILTERS, workflow: 'short@1.0.0' }}
        loading={false}
        onUpdateDraft={onUpdateDraft}
        onApply={onApply}
        onReset={onReset}
        onRefresh={onRefresh}
      />,
    );

    expect(screen.getByLabelText('Time range')).toHaveValue('24h');
    expect(screen.getByLabelText('Severity')).toHaveValue('');
    expect(screen.getByLabelText('Category')).toHaveValue('');
    expect(screen.getByLabelText('Boundary')).toHaveValue('');
    expect(screen.getByLabelText('Workflow')).toHaveValue('short@1.0.0');
    expect(screen.getByLabelText('Run ID')).toHaveValue('');
    expect(screen.getByLabelText('Step ID')).toHaveValue('');
    expect(screen.getByLabelText('Provider')).toHaveValue('');
    expect(screen.getByLabelText('Integration')).toHaveValue('');
    expect(screen.getByLabelText('Fingerprint')).toHaveValue('');

    await userEvent.selectOptions(screen.getByLabelText('Time range'), '7d');
    expect(onUpdateDraft).toHaveBeenCalledWith('range');
    await userEvent.type(screen.getByLabelText('Run ID'), 'run_1');
    expect(onUpdateDraft).toHaveBeenCalledWith('run');

    await userEvent.click(screen.getByRole('button', { name: 'Apply filters' }));
    expect(onApply).toHaveBeenCalledTimes(1);
    await userEvent.click(screen.getByRole('button', { name: 'Reset filters' }));
    expect(onReset).toHaveBeenCalledTimes(1);
    await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(onRefresh).toHaveBeenCalledTimes(1);
  });

  it('disables actions while loading', () => {
    render(
      <DiagnosticFilterForm
        idPrefix="diagnostic"
        draft={INITIAL_DIAGNOSTIC_FILTERS}
        loading
        onUpdateDraft={vi.fn(() => () => {})}
        onApply={vi.fn()}
        onReset={vi.fn()}
        onRefresh={vi.fn()}
      />,
    );

    const apply = screen.getByRole('button', {
      name: 'Loading errors and warnings…',
    });
    expect(apply).toBeDisabled();
    expect(apply).toHaveAttribute('aria-busy', 'true');
    expect(screen.getByRole('button', { name: 'Reset filters' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Refresh' })).toBeDisabled();
  });
});
