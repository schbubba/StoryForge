import { describe, expect, it } from 'vitest';
import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  addInput,
  addModel,
  addOutput,
  changeInputModel,
  moveItem,
  removeInput,
  removeStep,
  renameInput,
  summaryOf,
  updateInput,
  updateOutputSource,
} from './draftOperations';

function baseDraft(overrides: Partial<BuilderDraft> = {}): BuilderDraft {
  return {
    draftId: 'draft-1',
    schema: 'storyforge.workflow/v2',
    id: 'demo',
    name: 'Demo',
    version: '1.0.0',
    description: 'Demo draft',
    category: null,
    subcategory: null,
    metadata: {},
    requiredCapabilities: [],
    inputs: [],
    outputs: [],
    models: [],
    steps: [],
    createdAt: '2026-12-19T00:00:00Z',
    updatedAt: '2026-12-19T00:00:00Z',
    publishedVersions: [],
    ...overrides,
  } as BuilderDraft;
}

function step(id: string) {
  return {
    id,
    type: 'text.generate',
    version: '1.0.0',
    description: '',
    metadata: {},
    configuration: {},
    inputs: [],
    outputs: [{ name: 'text', model: 'models/response.yaml' }],
    dependsOn: [],
    when: null,
  };
}

describe('draftOperations', () => {
  it('builds a draft summary and adds a default model and input', () => {
    const draft = baseDraft({ publishedVersions: ['1.0.0'] });
    expect(summaryOf(draft)).toEqual({
      draftId: 'draft-1',
      id: 'demo',
      name: 'Demo',
      version: '1.0.0',
      description: 'Demo draft',
      createdAt: '2026-12-19T00:00:00Z',
      updatedAt: '2026-12-19T00:00:00Z',
      publishedVersions: ['1.0.0'],
    });

    const withModel = addModel(baseDraft());
    expect(withModel.models).toHaveLength(1);
    expect(withModel.models[0]).toMatchObject({
      id: 'model',
      path: 'models/model.yaml',
      kind: 'object',
    });

    const withInput = addInput(
      baseDraft({
        models: withModel.models,
        inputs: [{ name: 'input-1', model: '', required: true, description: '' }],
      }),
    );
    expect(withInput.inputs.map((input) => input.name)).toEqual([
      'input-1',
      'input',
    ]);
    expect(withInput.inputs[1].model).toBe('models/model.yaml');
  });

  it('renames, updates and removes inputs while keeping step bindings in sync', () => {
    const draft = baseDraft({
      models: [
        {
          id: 'request',
          name: 'Request',
          version: '1.0.0',
          kind: 'object',
          description: '',
          path: 'models/request.yaml',
          fields: [],
        },
      ],
      inputs: [
        { name: 'brief', model: 'models/request.yaml', required: true, description: '' },
      ],
      steps: [
        {
          ...step('generate'),
          inputs: [
            { name: 'request', model: 'models/request.yaml', from: 'inputs.brief' },
            { name: 'other', model: 'models/request.yaml', from: 'inputs.topic' },
          ],
        },
      ],
    });

    const renamed = renameInput(draft, 0, 'prompt');
    expect(renamed.inputs[0].name).toBe('prompt');
    expect(renamed.steps[0].inputs.map((input) => input.from)).toEqual([
      'inputs.prompt',
      'inputs.topic',
    ]);

    const remodelled = changeInputModel(renamed, 0, 'models/new.yaml');
    expect(remodelled.inputs[0].model).toBe('models/new.yaml');
    expect(remodelled.steps[0].inputs[0].model).toBe('models/new.yaml');

    const updated = updateInput(remodelled, 0, {
      required: false,
      description: 'Prompt text',
    });
    expect(updated.inputs[0]).toMatchObject({
      required: false,
      description: 'Prompt text',
    });

    const removed = removeInput(updated, 0);
    expect(removed.inputs).toEqual([]);
    expect(removed.steps[0].inputs.map((input) => input.from)).toEqual([
      null,
      'inputs.topic',
    ]);
  });

  it('upgrades outputs and removes references to a deleted step', () => {
    const generated = step('generate');
    const review = {
      ...step('review'),
      outputs: [],
      dependsOn: ['generate'],
      when: 'generate.text == "ok"',
      inputs: [
        { name: 'request', model: 'models/response.yaml', from: 'generate.text' },
      ],
    };
    const draft = baseDraft({
      schema: 'storyforge.workflow/v1',
      outputs: [
        { name: 'result', model: 'models/response.yaml', from: 'generate.text' },
      ],
      steps: [generated, review],
    });

    const withOutput = addOutput(draft);
    expect(withOutput.schema).toBe('storyforge.workflow/v2');
    expect(withOutput.outputs[1]).toMatchObject({
      name: 'output',
      model: 'models/response.yaml',
      from: 'generate.text',
    });

    const sourced = updateOutputSource(
      baseDraft({
        steps: [generated],
        outputs: [{ name: 'result', model: '', from: '' }],
      }),
      0,
      'generate.text',
    );
    expect(sourced.outputs[0]).toMatchObject({
      from: 'generate.text',
      model: 'models/response.yaml',
    });

    const removed = removeStep(draft, 0);
    expect(removed.outputs).toEqual([]);
    expect(removed.steps).toHaveLength(1);
    expect(removed.steps[0].dependsOn).toEqual([]);
    expect(removed.steps[0].when).toBeNull();
    expect(removed.steps[0].inputs[0].from).toBeNull();
  });

  it('moves items and returns a copy when the target is out of range', () => {
    expect(moveItem(['a', 'b', 'c'], 0, 2)).toEqual(['b', 'c', 'a']);
    const items = ['a', 'b'];
    const unchanged = moveItem(items, 0, -1);
    expect(unchanged).toEqual(items);
    expect(unchanged).not.toBe(items);
  });
});
