import { describe, expect, it } from 'vitest';
import { projectDeliverableRows, runDeliverableRows } from './deliverables';
import type {
  ArtifactFamily,
  WorkflowDetail,
  WorkflowRunArtifact,
  WorkflowRunSummary,
} from '../api/client';

const run: WorkflowRunSummary = {
  runId: 'run_1',
  workflowId: 'studio',
  workflowVersion: '1.0.0',
  status: 'succeeded',
  error: null,
  createdAt: '2026-12-16T00:00:00Z',
  updatedAt: '2026-12-16T00:01:00Z',
  projectId: 'project_1',
};

const workflow = {
  id: 'studio',
  name: 'Studio',
  version: '1.0.0',
  description: 'Renders media.',
  schema: 'storyforge.workflow/v2',
  path: 'workflows/studio',
  metadata: {},
  runtimeContract: 'storyforge.workflow-runtime/v1',
  requiredCapabilities: [],
  inputs: [],
  outputs: [
    { name: 'video', model: 'models/video.yaml', from: 'render.video' },
  ],
  models: [
    {
      id: 'video',
      name: 'Video',
      version: '1.0.0',
      kind: 'binary' as const,
      description: 'An MP4.',
      path: 'models/video.yaml',
      fields: [],
    },
  ],
  steps: [],
} as unknown as WorkflowDetail;

const families: ArtifactFamily[] = [
  {
    artifactId: 'studio:render:video',
    artifactType: 'step-output',
    episodeId: null,
    versions: [
      {
        artifactId: 'studio:render:video',
        version: 2,
        artifactType: 'step-output',
        status: 'draft',
        episodeId: null,
        contentHash: 'b'.repeat(64),
        runId: 'run_1',
        stepId: 'render',
        attempt: 1,
        mediaType: 'video/mp4',
        byteLength: 2048,
        createdAt: '2026-12-16T00:00:30Z',
      },
    ],
  },
  {
    artifactId: 'studio:render',
    artifactType: 'step-output',
    episodeId: null,
    versions: [
      {
        artifactId: 'studio:render',
        version: 1,
        artifactType: 'step-output',
        status: 'draft',
        episodeId: null,
        contentHash: 'a'.repeat(64),
        runId: 'run_1',
        stepId: 'render',
        attempt: 1,
        mediaType: 'application/json',
        byteLength: 512,
        createdAt: '2026-12-16T00:00:30Z',
      },
    ],
  },
];

const runArtifacts: WorkflowRunArtifact[] = [
  {
    stepId: 'render',
    attempt: 1,
    artifactId: 'b'.repeat(64),
    mediaType: 'video/mp4',
    byteLength: 2048,
    source: 'step:render#1',
    createdAt: '2026-12-16T00:00:30Z',
    outputs: ['video'],
  },
  {
    stepId: 'render',
    attempt: 1,
    artifactId: 'a'.repeat(64),
    mediaType: 'application/json',
    byteLength: 512,
    source: 'step:render#1',
    createdAt: '2026-12-16T00:00:30Z',
    outputs: [],
  },
];

describe('link binary declared outputs', () => {
  it('links project deliverables to the binary family and not the JSON family', () => {
    const rows = projectDeliverableRows(workflow, families, [run]);
    const versions = rows[0].versions;
    expect(versions).toEqual([
      {
        artifactId: 'studio:render:video',
        version: 2,
        runId: 'run_1',
      },
    ]);
  });

  it('links run deliverables to the slotted binary artifact only', () => {
    const rows = runDeliverableRows(workflow, 'run_1', runArtifacts, families);
    const versions = rows[0].versions;
    expect(versions).toEqual([
      {
        artifactId: 'studio:render:video',
        version: 2,
        runId: 'run_1',
        attempt: 1,
      },
    ]);
  });
});
