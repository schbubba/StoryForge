import { describe, expect, it } from 'vitest';
import type { WorkflowPort } from '../../lib/workflowBuilder';
import { contracts, makeDraft, makeSecondStep, makeStep } from './stepEditorFixtures';
import {
  applyConditionToDraft,
  changeStepIdInDraft,
  conditionPathOptions,
  missingPorts,
  modelOptionsForKind,
  parseCondition,
  portFor,
  renameStepInDraft,
  updateConfigurationInDraft,
  updateStepInDraft,
} from './stepEditorHelpers';
import {
  addInputPortInDraft,
  changeInputPortInDraft,
  changeInputSourceInDraft,
  removeInputInDraft,
  updateInputInDraft,
} from './stepInputUpdates';
import {
  addOutputPortInDraft,
  changeOutputPortInDraft,
  removeOutputInDraft,
  updateOutputInDraft,
} from './stepOutputUpdates';
import { applyStepTypeChange } from './stepTypeChange';

const inputPorts: WorkflowPort[] = [
  { name: 'request', kind: 'object', required: true, description: 'Request.' },
  { name: 'style', kind: 'text', required: false, description: 'Style.' },
];

const outputPorts: WorkflowPort[] = [
  { name: 'media', kind: 'binary', required: true, description: 'Media.' },
  { name: 'preview', kind: 'text', required: false, description: 'Preview.' },
];

describe('step editor helpers', () => {
  it('parses condition text and lists condition output paths', () => {
    expect(parseCondition(null)).toEqual({ path: '', operator: '>=', value: '' });
    expect(parseCondition('review.score >= 4')).toEqual({
      path: 'review.score',
      operator: '>=',
      value: '4',
    });
    expect(parseCondition('review.status == "ready"')).toEqual({
      path: 'review.status',
      operator: '==',
      value: '"ready"',
    });
    expect(parseCondition('review.score')).toEqual({
      path: 'review.score',
      operator: '>=',
      value: '',
    });

    const draft = makeDraft({
      steps: [
        makeStep(),
        makeSecondStep({
          outputs: [
            { name: 'data', model: 'models/request.yaml' },
            { name: 'text', model: 'models/response.yaml' },
          ],
        }),
      ],
    });
    expect(conditionPathOptions(draft, 'generate')).toEqual([
      'fetch.data',
      'fetch.data.topic',
      'fetch.text',
    ]);
    expect(conditionPathOptions(draft, 'fetch')).toEqual(['generate.text']);
  });

  it('renames step ids across outputs, inputs, dependencies and conditions', () => {
    const draft = makeDraft({
      outputs: [
        { name: 'final', model: 'models/response.yaml', from: 'generate.text' },
      ],
      steps: [
        makeStep({
          inputs: [
            { name: 'request', model: 'models/request.yaml', from: 'inputs.brief' },
          ],
          when: 'generate.text == "ready"',
        }),
        makeSecondStep({
          dependsOn: ['generate'],
          inputs: [
            { name: 'request', model: 'models/request.yaml', from: 'generate.text' },
          ],
          when: 'generate.text | bad',
        }),
      ],
    });

    const renamed = renameStepInDraft(draft, 'generate', 'draft');
    expect(renamed.outputs[0].from).toBe('draft.text');
    expect(renamed.steps[0].when).toBe('draft.text == "ready"');
    expect(renamed.steps[1].dependsOn).toEqual(['draft']);
    expect(renamed.steps[1].inputs[0].from).toBe('draft.text');
    expect(renamed.steps[1].when).toBe('draft.text | bad');
    expect(renameStepInDraft(draft, '', 'x')).toBe(draft);
    expect(renameStepInDraft(draft, 'generate', 'generate')).toBe(draft);

    const changed = changeStepIdInDraft(draft, 0, 'draft');
    expect(changed.steps[0].id).toBe('draft');
    expect(changed.steps[1].dependsOn).toEqual(['draft']);
    expect(changed.outputs[0].from).toBe('draft.text');
  });

  it('reconciles step type changes for ports, description, service binding and capabilities', () => {
    const draft = makeDraft({
      steps: [
        makeStep({
          inputs: [
            { name: 'request', model: 'models/request.yaml', from: 'inputs.brief' },
            { name: 'style', model: 'models/response.yaml', from: null },
          ],
          outputs: [{ name: 'text', model: 'models/response.yaml' }],
          serviceKind: 'inference:conn-1',
          operation: 'chat',
        }),
      ],
    });
    const media = contracts.stepTypes.find((type) => type.id === 'media.render')!;
    const changed = applyStepTypeChange(draft, 0, contracts, media);
    expect(changed.steps[0].type).toBe('media.render');
    expect(changed.steps[0].description).toBe('Generate the response from the brief.');
    expect(changed.steps[0].inputs).toEqual([
      { name: 'request', model: 'models/request.yaml', from: 'inputs.brief' },
      { name: 'style', model: 'models/response.yaml', from: null },
    ]);
    expect(changed.steps[0].outputs).toEqual([
      { name: 'media', model: 'models/media.yaml' },
    ]);
    expect(changed.steps[0].serviceKind).toBeNull();
    expect(changed.steps[0].operation).toBeNull();
    expect(changed.requiredCapabilities).toEqual([
      'text-generation@1.0.0',
      'media-generation@1.0.0',
    ]);
    expect(draft.steps[0].type).toBe('text.generate');

    const analyze = contracts.stepTypes.find((type) => type.id === 'text.analyze')!;
    const remapped = applyStepTypeChange(
      makeDraft({
        steps: [makeStep({ description: '', inputs: [{ name: 'request', model: 'models/request.yaml', from: null }], outputs: [] })],
      }),
      0,
      contracts,
      analyze,
    );
    expect(remapped.steps[0].description).toBe('Analyze text');
    expect(remapped.steps[0].inputs).toEqual([
      { name: 'request', model: 'models/response.yaml', from: null },
    ]);
    expect(remapped.steps[0].outputs).toEqual([
      { name: 'summary', model: 'models/response.yaml' },
    ]);
    expect(remapped.requiredCapabilities).toEqual(['text-generation@1.0.0']);

    const generate = contracts.stepTypes.find((type) => type.id === 'text.generate')!;
    const same = applyStepTypeChange(draft, 0, contracts, generate);
    expect(same.steps[0].serviceKind).toBe('inference:conn-1');
    expect(same.steps[0].operation).toBe('chat');
  });

  it('updates configuration values and removes unknown keys', () => {
    const draft = makeDraft({
      steps: [makeStep({ configuration: { instruction: 'Write.', legacy: 'x' } })],
    });
    expect(updateConfigurationInDraft(draft, 0, 'format', 'json').steps[0].configuration).toEqual({
      instruction: 'Write.',
      legacy: 'x',
      format: 'json',
    });
    expect(updateConfigurationInDraft(draft, 0, 'legacy', '').steps[0].configuration).toEqual({
      instruction: 'Write.',
    });
    expect(updateConfigurationInDraft(draft, 0, 'template', '').steps[0].configuration).toEqual({
      instruction: 'Write.',
      legacy: 'x',
    });
    expect(draft.steps[0].configuration.legacy).toBe('x');
  });

  it('updates inputs, ports, sources, dependencies and optional inputs', () => {
    const draft = makeDraft({
      steps: [
        makeStep({
          inputs: [
            { name: 'request', model: 'models/request.yaml', from: 'fetch.data' },
          ],
        }),
        makeSecondStep(),
      ],
    });
    expect(updateInputInDraft(draft, 0, 0, { model: 'models/response.yaml' }).steps[0].inputs[0].model).toBe(
      'models/response.yaml',
    );

    const sameKind = changeInputPortInDraft(draft, 0, inputPorts, 0, 'request');
    expect(sameKind.steps[0].inputs[0]).toEqual({
      name: 'request',
      model: 'models/request.yaml',
      from: 'fetch.data',
    });
    const changedKind = changeInputPortInDraft(draft, 0, inputPorts, 0, 'style');
    expect(changedKind.steps[0].inputs[0]).toEqual({
      name: 'style',
      model: 'models/response.yaml',
      from: null,
    });

    const fromInput = changeInputSourceInDraft(draft, 0, inputPorts, 0, 'inputs.brief');
    expect(fromInput.steps[0].inputs[0]).toEqual({
      name: 'request',
      model: 'models/request.yaml',
      from: 'inputs.brief',
    });
    const fromStep = changeInputSourceInDraft(draft, 0, inputPorts, 0, 'fetch.data');
    expect(fromStep.steps[0].inputs[0]).toEqual({
      name: 'request',
      model: 'models/request.yaml',
      from: 'fetch.data',
    });
    expect(fromStep.steps[0].dependsOn).toEqual(['fetch']);
    const cleared = changeInputSourceInDraft(draft, 0, inputPorts, 0, '');
    expect(cleared.steps[0].inputs[0].from).toBeNull();
    const unknown = changeInputSourceInDraft(draft, 0, inputPorts, 0, 'other.output');
    expect(unknown.steps[0].inputs[0].from).toBe('other.output');

    const cyclic = makeDraft({
      steps: [
        makeStep({ inputs: [{ name: 'request', model: 'models/request.yaml', from: null }] }),
        makeSecondStep({ dependsOn: ['generate'] }),
      ],
    });
    const cycleResult = changeInputSourceInDraft(cyclic, 0, inputPorts, 0, 'fetch.data');
    expect(cycleResult.steps[0].inputs[0].from).toBe('fetch.data');
    expect(cycleResult.steps[0].dependsOn).toEqual([]);

    expect(addInputPortInDraft(draft, 0, inputPorts[1]).steps[0].inputs.at(-1)).toEqual({
      name: 'style',
      model: 'models/response.yaml',
      from: null,
    });
    expect(removeInputInDraft(draft, 0, 0).steps[0].inputs).toEqual([]);
    expect(portFor(inputPorts, 'style')?.kind).toBe('text');
    expect(missingPorts(inputPorts, draft.steps[0].inputs, false).map((port) => port.name)).toEqual(['style']);
    expect(modelOptionsForKind(draft, 'object')).toEqual(['models/request.yaml']);
    expect(modelOptionsForKind(draft, null)).toEqual([
      'models/request.yaml',
      'models/response.yaml',
      'models/media.yaml',
    ]);
  });

  it('updates outputs, ports and optional outputs', () => {
    const draft = makeDraft({
      steps: [
        makeStep({
          outputs: [{ name: 'preview', model: 'models/response.yaml' }],
        }),
      ],
    });
    expect(updateOutputInDraft(draft, 0, 0, { model: 'models/media.yaml' }).steps[0].outputs[0].model).toBe(
      'models/media.yaml',
    );
    const sameKind = changeOutputPortInDraft(draft, 0, outputPorts, 0, 'preview');
    expect(sameKind.steps[0].outputs).toEqual([
      { name: 'preview', model: 'models/response.yaml' },
    ]);
    const changedKind = changeOutputPortInDraft(draft, 0, outputPorts, 0, 'media');
    expect(changedKind.steps[0].outputs).toEqual([
      { name: 'media', model: 'models/media.yaml' },
    ]);
    expect(addOutputPortInDraft(draft, 0, outputPorts[0]).steps[0].outputs.at(-1)).toEqual({
      name: 'media',
      model: 'models/media.yaml',
    });
    expect(removeOutputInDraft(draft, 0, 0).steps[0].outputs).toEqual([]);
  });

  it('applies condition changes and implied dependencies', () => {
    const draft = makeDraft({ steps: [makeStep(), makeSecondStep()] });
    const withCondition = applyConditionToDraft(draft, 0, 'fetch.data >= 4');
    expect(withCondition.steps[0].when).toBe('fetch.data >= 4');
    expect(withCondition.steps[0].dependsOn).toEqual(['fetch']);
    const cleared = applyConditionToDraft(withCondition, 0, null);
    expect(cleared.steps[0].when).toBeNull();
    expect(cleared.steps[0].dependsOn).toEqual(['fetch']);

    const cyclic = makeDraft({
      steps: [makeStep(), makeSecondStep({ dependsOn: ['generate'] })],
    });
    const cycleResult = applyConditionToDraft(cyclic, 0, 'fetch.data >= 4');
    expect(cycleResult.steps[0].when).toBe('fetch.data >= 4');
    expect(cycleResult.steps[0].dependsOn).toEqual([]);

    const selfCondition = applyConditionToDraft(draft, 0, 'generate.text == "x"');
    expect(selfCondition.steps[0].dependsOn).toEqual([]);
    const missing = applyConditionToDraft(draft, 0, 'missing.data == "x"');
    expect(missing.steps[0].dependsOn).toEqual([]);
  });

  it('updates one step without mutating the draft', () => {
    const draft = makeDraft();
    const updated = updateStepInDraft(draft, 0, { description: 'Changed.' });
    expect(updated.steps[0].description).toBe('Changed.');
    expect(draft.steps[0].description).toBe('Generate the response from the brief.');
  });
});
