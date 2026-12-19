import { describe, expect, it } from 'vitest';
import {
  buildTestInputs,
  connectionOptions,
  executionOrder,
  wouldCreateDependencyCycle,
  type WorkflowStep,
} from './workflowBuilder';
import type { BuilderDraft } from '../api/workflowBuilderApi';

const baseDraft: BuilderDraft = {
  draftId: 'draft_1',
  schema: 'storyforge.workflow/v2',
  id: 'workflow',
  name: 'Workflow',
  version: '1.0.0',
  description: '',
  category: null,
  subcategory: null,
  metadata: {},
  requiredCapabilities: [],
  inputs: [
    {
      name: 'brief',
      model: 'models/request.yaml',
      required: true,
      description: null,
    },
  ],
  outputs: [],
  models: [
    {
      id: 'request',
      name: 'Request',
      version: '1.0.0',
      kind: 'object',
      description: '',
      path: 'models/request.yaml',
      fields: [
        {
          name: 'topic',
          type: 'string',
          required: true,
          description: null,
          model: null,
          items: null,
          constraints: {},
        },
      ],
    },
    {
      id: 'text',
      name: 'Text',
      version: '1.0.0',
      kind: 'text',
      description: '',
      path: 'models/text.yaml',
      fields: [],
    },
  ],
  steps: [],
  createdAt: '2026-12-19T00:00:00Z',
  updatedAt: '2026-12-19T00:00:00Z',
  publishedVersions: [],
};

function step(id: string, dependsOn: string[] = []): WorkflowStep {
  return {
    id,
    type: 'text.generate',
    version: '1.0.0',
    description: id,
    metadata: {},
    configuration: {},
    inputs: [],
    outputs: [
      { name: 'text', model: 'models/text.yaml' },
      { name: 'result', model: 'models/request.yaml' },
    ],
    dependsOn,
    when: null,
    serviceKind: null,
    operation: null,
  };
}

describe('workflowBuilder helpers', () => {
  it('previews dependency order and reports cycles', () => {
    const ordered = executionOrder([
      step('second', ['first']),
      step('first'),
    ]);
    expect(ordered.cycleIds).toEqual([]);
    expect(ordered.items.map((item) => item.step.id)).toEqual([
      'first',
      'second',
    ]);
    expect(ordered.items.map((item) => item.position)).toEqual([1, 2]);

    const cycle = executionOrder([
      step('first', ['second']),
      step('second', ['first']),
    ]);
    expect(cycle.cycleIds).toEqual(['first', 'second']);
    expect(cycle.items.every((item) => item.position === null)).toBe(true);
  });

  it('offers compatible connections and blocks dependency cycles', () => {
    const draft = {
      ...baseDraft,
      steps: [step('first'), step('second', ['first'])],
    };
    const options = connectionOptions(draft, 'second', 'text');
    expect(options.inputs).toEqual([]);
    expect(options.stepOutputs.map((option) => option.value)).toContain(
      'first.text',
    );
    expect(options.stepOutputs.map((option) => option.value)).not.toContain(
      'second.text',
    );
    const objectOptions = connectionOptions(draft, 'second', 'object');
    expect(objectOptions.inputs.map((option) => option.value)).toEqual([
      'inputs.brief',
    ]);
    expect(wouldCreateDependencyCycle(draft.steps, 'second', 'first')).toBe(
      false,
    );
    expect(wouldCreateDependencyCycle(draft.steps, 'first', 'second')).toBe(
      true,
    );
  });

  it('builds typed test inputs and reports field errors', () => {
    const missing = buildTestInputs(baseDraft, {});
    expect(missing.errors.brief).toBe('Input "brief" is required.');

    const invalid = buildTestInputs(baseDraft, { brief: 'not json' });
    expect(invalid.errors.brief).toBe('Input "brief" is not valid JSON.');

    const valid = buildTestInputs(baseDraft, {
      brief: '{"topic":"Tides"}',
    });
    expect(valid.errors).toEqual({});
    expect(valid.inputs).toEqual({ brief: { topic: 'Tides' } });
  });
});
