import { describe, expect, it } from 'vitest';
import type { WorkflowDetail } from '../api/client';
import {
  createItemDraft,
  errorsForInput,
  errorsWithoutInput,
  toFormDraft,
  toJsonDraft,
  validateBatchItem,
} from './batchCreate';

const workflow: WorkflowDetail = {
  id: 'episode-workflow',
  name: 'Episode workflow',
  version: '1.0.0',
  description: 'Test workflow.',
  schema: 'storyforge.workflow/v2',
  path: 'episode-workflow',
  metadata: {},
  runtimeContract: 'storyforge.workflow-runtime/v1',
  requiredCapabilities: [],
  inputSchema: {
    type: 'object',
    properties: {
      brief: {
        type: 'object',
        properties: {
          title: { type: 'string', description: 'Episode title.' },
        },
        required: ['title'],
        additionalProperties: false,
        description: 'The brief.',
      },
    },
    required: ['brief'],
    additionalProperties: false,
  },
  outputSchema: {},
  inputs: [
    {
      name: 'brief',
      model: 'models/brief.yaml',
      required: true,
      description: 'The brief.',
    },
  ],
  outputs: [],
  models: [
    {
      id: 'brief',
      name: 'Episode brief',
      version: '1.0.0',
      kind: 'object',
      description: 'The brief.',
      path: 'models/brief.yaml',
      fields: [
        {
          name: 'title',
          type: 'string',
          required: true,
          description: 'Episode title.',
          constraints: {},
        },
      ],
    },
  ],
  steps: [],
  scope: 'installation',
};

describe('batch create helpers', () => {
  it('creates independent item drafts from the workflow inputs', () => {
    const first = createItemDraft(workflow, 1);
    const second = createItemDraft(workflow, 2);

    expect(first).toEqual({
      key: 1,
      drafts: {
        brief: { mode: 'form', values: {}, extras: {} },
      },
      errors: {},
    });
    expect(second.key).toBe(2);
    expect(second.drafts).not.toBe(first.drafts);
  });

  it('keeps errors scoped to one input', () => {
    const errors = {
      brief: 'Required.',
      'brief.title': 'Too short.',
      other: 'Other error.',
    };

    expect(errorsForInput(errors, 'brief')).toEqual({
      '': 'Required.',
      title: 'Too short.',
    });
    expect(errorsWithoutInput(errors, 'brief')).toEqual({
      other: 'Other error.',
    });
  });

  it('validates item drafts and maps present inputs for the payload', () => {
    const valid = createItemDraft(workflow, 1);
    valid.drafts.brief = {
      mode: 'form',
      values: { title: 'Short' },
      extras: {},
    };

    expect(validateBatchItem(workflow, valid)).toEqual({
      inputs: { brief: { title: 'Short' } },
      errors: {},
    });

    const missing = createItemDraft(workflow, 2);
    const result = validateBatchItem(workflow, missing);
    expect(result.inputs).toEqual({});
    expect(result.errors).toEqual({ 'brief.title': 'title is required.' });
  });

  it('converts drafts between form and JSON modes', () => {
    const input = workflow.inputs[0];
    const formDraft = {
      mode: 'form' as const,
      values: { title: 'Short' },
      extras: {},
    };

    const jsonDraft = toJsonDraft(workflow, input, formDraft);
    expect(jsonDraft).toEqual({
      mode: 'json',
      text: '{\n  "title": "Short"\n}',
    });
    expect(toFormDraft(workflow, input, jsonDraft ?? undefined)).toEqual({
      draft: {
        mode: 'form',
        values: { title: 'Short' },
        extras: {},
      },
    });
    expect(
      toFormDraft(workflow, input, { mode: 'json', text: '{' }),
    ).toEqual({ error: 'Input "brief" is not valid JSON.' });
  });
});
