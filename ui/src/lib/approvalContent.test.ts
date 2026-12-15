import { describe, expect, it } from 'vitest';
import type { ArtifactFamily, ArtifactVersionSummary, WorkflowDetail } from '../api/client';
import {
  findInputVersion,
  formatApprovalContent,
  inputLabel,
  nextStepNames,
  sourceStepFor,
} from './approvalContent';

const version = (
  artifactId: string,
  stepId: string,
  runId: string,
  number: number,
): ArtifactVersionSummary => ({
  artifactId,
  version: number,
  artifactType: 'step-output',
  status: 'draft',
  episodeId: null,
  contentHash: 'a'.repeat(64),
  runId,
  stepId,
  attempt: number,
  mediaType: 'text/plain',
  byteLength: 4,
  createdAt: '2026-12-14T00:00:00Z',
  fileName: null,
});

describe('approval content helpers', () => {
  it('reads the source step and ignores run inputs', () => {
    expect(sourceStepFor('collect.result')).toBe('collect');
    expect(sourceStepFor('readme.text')).toBe('readme');
    expect(sourceStepFor('inputs.brief')).toBeNull();
    expect(sourceStepFor(null)).toBeNull();
    expect(sourceStepFor('missing-dot')).toBeNull();
  });

  it('picks the newest version from this run and source step', () => {
    const families: ArtifactFamily[] = [
      {
        artifactId: 'workflow:collect',
        artifactType: 'step-output',
        episodeId: null,
        versions: [
          version('workflow:collect', 'collect', 'run_1', 1),
          version('workflow:collect', 'collect', 'run_1', 2),
          version('workflow:collect', 'collect', 'run_2', 3),
        ],
      },
      {
        artifactId: 'workflow:other',
        artifactType: 'step-output',
        episodeId: null,
        versions: [version('workflow:other', 'other', 'run_1', 4)],
      },
    ];

    const found = findInputVersion(families, 'run_1', 'collect');
    expect(found?.artifactId).toBe('workflow:collect');
    expect(found?.version.version).toBe(2);
    expect(findInputVersion(families, 'run_2', 'collect')?.version.version).toBe(3);
    expect(findInputVersion(families, 'run_3', 'collect')).toBeNull();
  });

  it('formats JSON content and labels known approval inputs', () => {
    expect(formatApprovalContent('application/json', '{"title":"Draft"}')).toBe(
      '{\n  "title": "Draft"\n}',
    );
    expect(formatApprovalContent('application/json', 'not json')).toBe('not json');
    expect(formatApprovalContent('text/markdown', '# README')).toBe('# README');
    expect(inputLabel('subject')).toBe('Subject');
    expect(inputLabel('cover')).toBe('Cover');
    expect(inputLabel('readme')).toBe('README');
    expect(inputLabel('draft_title')).toBe('Draft title');
  });

  it('lists direct next steps only after approval', () => {
    const workflow = {
      steps: [
        { id: 'review', dependsOn: ['draft'] },
        { id: 'bundle', dependsOn: ['review'] },
        { id: 'publish', dependsOn: ['bundle'] },
      ],
    } as WorkflowDetail;
    expect(nextStepNames(workflow, 'review', 'approved')).toEqual(['bundle']);
    expect(nextStepNames(workflow, 'review', 'rejected')).toEqual([]);
    expect(nextStepNames(null, 'review', 'approved')).toEqual([]);
  });
});
