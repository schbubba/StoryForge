import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { RoleSelector } from './RoleSelector';

describe('RoleSelector', () => {
  it('adds and removes assignable roles', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(
      <RoleSelector
        legend="Invitation roles"
        roles={['viewer']}
        onChange={onChange}
      />,
    );

    const group = screen.getByRole('group', { name: 'Invitation roles' });
    expect(group).toBeInTheDocument();
    expect(screen.getByLabelText('viewer')).toBeChecked();
    expect(screen.getByLabelText('manager')).not.toBeChecked();

    await user.click(screen.getByLabelText('manager'));
    expect(onChange).toHaveBeenCalledWith(['viewer', 'manager']);

    await user.click(screen.getByLabelText('viewer'));
    expect(onChange).toHaveBeenCalledWith([]);
  });
});
