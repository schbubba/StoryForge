import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { reply } from '../test/reply';
import {
  SessionPermissionsBoundary,
  SessionPermissionsProvider,
  useSessionPermissions,
} from './sessionPermissions';

function Probe({ label }: { label: string }) {
  const { scopes, permissions, actor, can, selfService } =
    useSessionPermissions();
  return (
    <p>
      {label}: {actor ?? 'none'} | {scopes?.join(', ') ?? 'none'} |{' '}
      {permissions?.join(', ') ?? 'none'} | create={String(can('project.create', 'run'))} |
      self={String(selfService)}
    </p>
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('session permissions', () => {
  it('shares one provider value across components', () => {
    render(
      <SessionPermissionsProvider
        identity={{
          actor: 'viewer',
          scopes: ['read', 'run'],
          permissions: ['project.read'],
        }}
      >
        <Probe label="first" />
        <Probe label="second" />
      </SessionPermissionsProvider>,
    );

    expect(
      screen.getByText('first: viewer | read, run | project.read | create=false | self=false'),
    ).toBeInTheDocument();
    expect(
      screen.getByText('second: viewer | read, run | project.read | create=false | self=false'),
    ).toBeInTheDocument();
  });

  it('loads the session once for a page boundary and shares it', async () => {
    const fetchMock = vi.fn().mockResolvedValue(
      reply({
        mode: 'Network',
        actor: 'owner',
        scopes: ['read', 'run', 'approve', 'admin'],
        permissions: ['project.read', 'workflow.execute', 'project.create'],
        kind: 'user',
        principalType: 'user',
      }),
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <SessionPermissionsBoundary>
        <Probe label="first" />
        <Probe label="second" />
      </SessionPermissionsBoundary>,
    );

    await waitFor(() =>
      expect(
        screen.getByText(
          'first: owner | read, run, approve, admin | project.read, workflow.execute, project.create | create=true | self=true',
        ),
      ).toBeInTheDocument(),
    );
    expect(
      screen.getByText(
        'second: owner | read, run, approve, admin | project.read, workflow.execute, project.create | create=true | self=true',
      ),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledWith('/api/auth/me', expect.anything());
  });

  it('uses legacy scopes when the API omits permissions', () => {
    render(
      <SessionPermissionsProvider identity={{ actor: 'owner', scopes: ['read', 'run'] }}>
        <Probe label="legacy" />
      </SessionPermissionsProvider>,
    );

    expect(
      screen.getByText('legacy: owner | read, run | none | create=true | self=false'),
    ).toBeInTheDocument();
  });
});
