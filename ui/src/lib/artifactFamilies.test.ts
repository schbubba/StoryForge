import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ArtifactFamily, ArtifactVersionSummary } from '../api/client';
import { reply } from '../test/reply';
import {
  artifactVersionCount,
  loadProjectFamilies,
  mergeArtifactFamilies,
} from './artifactFamilies';

const version = (
  artifactId: string,
  number: number,
): ArtifactVersionSummary => ({
  artifactId,
  version: number,
  artifactType: 'step-output',
  status: 'draft',
  episodeId: null,
  contentHash: 'a'.repeat(64),
  runId: 'run_1',
  stepId: 'collect',
  attempt: number,
  mediaType: 'text/plain',
  byteLength: 4,
  createdAt: '2026-12-14T00:00:00Z',
  fileName: null,
});

const upload: ArtifactFamily = {
  artifactId: 'upload_1',
  artifactType: 'upload',
  episodeId: null,
  versions: [{ ...version('upload_1', 1), artifactType: 'upload', runId: '' }],
};

const collect: ArtifactFamily = {
  artifactId: 'workflow:collect',
  artifactType: 'step-output',
  episodeId: null,
  versions: [version('workflow:collect', 1)],
};

afterEach(() => vi.unstubAllGlobals());

describe('artifact family helpers', () => {
  it('merges versions by ascending version and ignores the upload offset', () => {
    expect(artifactVersionCount([upload, collect])).toBe(1);
    const merged = mergeArtifactFamilies([collect, upload], [
      { ...collect, versions: [version('workflow:collect', 2)] },
    ]);
    expect(merged.map((family) => family.artifactId)).toEqual([
      'workflow:collect',
      'upload_1',
    ]);
    expect(merged[0].versions.map((item) => item.version)).toEqual([1, 2]);
  });

  it('pages artifact versions without moving the offset for uploads', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(
        reply({
          families: [upload, collect],
          offset: 0,
          limit: 200,
          total: 2,
          hasMore: true,
        }),
      )
      .mockResolvedValueOnce(
        reply({
          families: [{ ...collect, versions: [version('workflow:collect', 2)] }],
          offset: 1,
          limit: 200,
          total: 2,
          hasMore: false,
        }),
      );
    vi.stubGlobal('fetch', fetchMock);

    const families = await loadProjectFamilies('project_1');
    expect(fetchMock).toHaveBeenNthCalledWith(
      2,
      '/api/projects/project_1/artifacts?limit=200&offset=1',
      expect.anything(),
    );
    expect(
      families
        .find((family) => family.artifactId === 'workflow:collect')
        ?.versions.map((item) => item.version),
    ).toEqual([1, 2]);
  });
});
