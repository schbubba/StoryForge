import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ProjectSummary } from '../../api/client';
import { reply } from '../../test/reply';
import { loadOrganizationProjects } from './organizationProjects';

const timestamp = '2026-12-19T00:00:00Z';

function project(
  projectId: string,
  organizationId: string | null,
): ProjectSummary {
  return {
    projectId,
    name: projectId,
    description: null,
    status: 'active',
    runCount: 0,
    createdAt: timestamp,
    updatedAt: timestamp,
    organizationId,
  };
}

afterEach(() => vi.unstubAllGlobals());

describe('loadOrganizationProjects', () => {
  it('loads every page and filters projects for the selected organization', async () => {
    const firstPage = Array.from({ length: 100 }, (_, index) =>
      project(`p${index}`, index === 0 ? 'other_org' : 'org_local'),
    );
    const secondPage = [
      project('p100', null),
      project('p101', 'other_org'),
      project('p102', 'org_local'),
    ];
    const requestedUrls: string[] = [];
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      requestedUrls.push(url);
      if (url.includes('offset=100')) {
        return Promise.resolve(reply(secondPage));
      }
      return Promise.resolve(reply(firstPage));
    });
    vi.stubGlobal('fetch', fetchMock);

    const result = await loadOrganizationProjects('org_local');

    expect(requestedUrls).toEqual([
      '/api/projects?includeArchived=true&limit=100',
      '/api/projects?includeArchived=true&limit=100&offset=100',
    ]);
    const ids = result.map((item) => item.projectId);
    expect(ids).toHaveLength(101);
    expect(ids).not.toContain('p0');
    expect(ids).toContain('p1');
    expect(ids).toContain('p100');
    expect(ids).toContain('p102');
    expect(ids).not.toContain('p101');
  });
});
