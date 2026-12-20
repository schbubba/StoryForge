import { describe, expect, it } from 'vitest';
import type { WorkflowDetail } from '../api/client';
import {
  draftFromObject,
  formDraftToJsonText,
  inputDraftToValue,
  mapMarkdownBrief,
  serverInputErrors,
  validateModelValue,
  type WorkflowModel,
} from './workflowInputs';

const episodeBriefModel: WorkflowModel = {
  id: 'episode-brief',
  name: 'Episode brief',
  version: '1.0.0',
  kind: 'object',
  description: 'The episode brief.',
  path: 'models/episode-brief.yaml',
  fields: [
    {
      name: 'title',
      type: 'string',
      required: true,
      description: 'Episode title.',
      constraints: { 'min-length': '1', 'max-length': '5' },
    },
    {
      name: 'premise',
      type: 'string',
      required: true,
      description: 'The story seed.',
      constraints: {},
    },
    {
      name: 'lengthMinutes',
      type: 'integer',
      required: false,
      description: 'Requested length.',
      constraints: { minimum: '1', maximum: '60' },
    },
    {
      name: 'constraints',
      type: 'array',
      required: false,
      description: 'Prose constraints.',
      constraints: { 'max-items': '2' },
      items: { type: 'string' },
    },
    {
      name: 'tone',
      type: 'string',
      required: false,
      description: 'Tone.',
      constraints: {},
    },
  ],
};

const baseDetail: WorkflowDetail = {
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
          title: {
            type: 'string',
            minLength: 1,
            maxLength: 5,
            description: 'Episode title.',
          },
          premise: { type: 'string', description: 'The story seed.' },
          lengthMinutes: {
            type: 'integer',
            minimum: 1,
            maximum: 60,
            description: 'Requested length.',
          },
          constraints: {
            type: 'array',
            maxItems: 2,
            items: { type: 'string' },
            description: 'Prose constraints.',
          },
          tone: { type: 'string', description: 'Tone.' },
        },
        required: ['title', 'premise'],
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
      model: 'models/episode-brief.yaml',
      required: true,
      description: 'The brief.',
    },
  ],
  outputs: [],
  models: [episodeBriefModel],
  steps: [],
  scope: 'installation',
};

describe('workflow input helpers', () => {
  it('maps markdown headings and bullets to model fields', () => {
    const mapping = mapMarkdownBrief(
      episodeBriefModel,
      `# The Quiet Part

## Premise
A detective returns to a quiet town.

## Tone
Warm and sharp.

## Length minutes
12

## Constraints
- Keep it family friendly
- End on a question
`,
    );
    expect(mapping.value).toEqual({
      title: 'The Quiet Part',
      premise: 'A detective returns to a quiet town.',
      tone: 'Warm and sharp.',
      lengthMinutes: 12,
      constraints: ['Keep it family friendly', 'End on a question'],
    });
    expect(mapping.fields).toContain('title');
  });

  it('reports invalid numeric markdown instead of dropping it', () => {
    const mapping = mapMarkdownBrief(
      episodeBriefModel,
      '## Length minutes\ntwelve\n',
    );
    expect(mapping.value.lengthMinutes).toBeUndefined();
    expect(mapping.errors.lengthMinutes).toMatch(/not a valid number/);
  });

  it('maps Field: value lines and uses the leading heading for the last required text', () => {
    const productModel: WorkflowModel = {
      id: 'product-brief',
      name: 'Product brief',
      version: '1.0.0',
      kind: 'object',
      description: 'A product brief.',
      path: 'models/product-brief.yaml',
      fields: [
        {
          name: 'productName',
          type: 'string',
          required: true,
          description: 'Name.',
          constraints: {},
        },
        {
          name: 'audience',
          type: 'string',
          required: true,
          description: 'Audience.',
          constraints: {},
        },
        {
          name: 'tone',
          type: 'string',
          required: true,
          description: 'Tone.',
          constraints: {},
        },
      ],
    };
    const mapping = mapMarkdownBrief(
      productModel,
      '# Acme Kit\n\nAudience: Freelancers\nTone: Calm and direct\n',
    );
    expect(mapping.value).toEqual({
      productName: 'Acme Kit',
      audience: 'Freelancers',
      tone: 'Calm and direct',
    });
  });

  it('maps plain markdown into a single-field text model', () => {
    const requestModel: WorkflowModel = {
      id: 'request',
      name: 'Request',
      version: '1.0.0',
      kind: 'object',
      description: 'A request.',
      path: 'models/request.yaml',
      fields: [
        {
          name: 'prompt',
          type: 'string',
          required: true,
          description: 'Prompt.',
          constraints: {},
        },
      ],
    };
    const mapping = mapMarkdownBrief(
      requestModel,
      '# Product note\n\nDescribe the new release.\n',
    );
    expect(mapping.value).toEqual({
      prompt: '# Product note\n\nDescribe the new release.',
    });
  });

  it('reports when markdown has no matching fields', () => {
    const mapping = mapMarkdownBrief(episodeBriefModel, 'A plain paragraph.');
    expect(mapping.fields).toEqual([]);
    expect(mapping.value).toEqual({});
  });

  it('validates form drafts and converts typed values', () => {
    const input = baseDetail.inputs[0];
    const valid = inputDraftToValue(baseDetail, input, {
      mode: 'form',
      values: {
        title: 'Short',
        premise: 'A premise',
        lengthMinutes: '12',
        constraints: 'First\nSecond',
      },
      extras: {},
    });
    expect(valid.present).toBe(true);
    expect(valid.value).toEqual({
      title: 'Short',
      premise: 'A premise',
      lengthMinutes: 12,
      constraints: ['First', 'Second'],
    });

    const errors = inputDraftToValue(baseDetail, input, {
      mode: 'form',
      values: {
        title: 'Too long title',
        lengthMinutes: 'abc',
        constraints: 'One\nTwo\nThree',
      },
      extras: {},
    });
    expect(errors.present).toBe(false);
    expect(errors.errors?.title).toContain('at most 5');
    expect(errors.errors?.premise).toBe('premise is required.');
    expect(errors.errors?.lengthMinutes).toContain('must be an integer');
    expect(errors.errors?.constraints).toContain('at most 2 items');
  });

  it('validates JSON input objects with the same model rules', () => {
    const errors = validateModelValue(baseDetail, episodeBriefModel, {
      title: 'Short',
      premise: 'A premise',
      lengthMinutes: 0,
    });
    expect(errors.lengthMinutes).toContain('at least 1');
  });

  it('keeps JSON types when a value does not fit a form control', () => {
    const wrongString = draftFromObject(episodeBriefModel, {
      title: 123,
      premise: 'A premise',
    });
    expect(wrongString.mode).toBe('json');
    if (wrongString.mode === 'json') {
      expect(JSON.parse(wrongString.text)).toEqual({
        title: 123,
        premise: 'A premise',
      });
    }

    const wrongInteger = draftFromObject(episodeBriefModel, {
      title: 'Short',
      premise: 'A premise',
      lengthMinutes: '12',
    });
    expect(wrongInteger.mode).toBe('json');
  });

  it('preserves an uploaded empty string array', () => {
    const draft = draftFromObject(episodeBriefModel, {
      title: 'Short',
      premise: 'A premise',
      constraints: [],
    });
    expect(draft.mode).toBe('form');
    const result = inputDraftToValue(baseDetail, baseDetail.inputs[0], draft);
    expect(result.present).toBe(true);
    expect(result.value).toEqual({
      title: 'Short',
      premise: 'A premise',
      constraints: [],
    });
  });

  it('round-trips a boolean form field through JSON', () => {
    const booleanModel: WorkflowModel = {
      id: 'boolean-model',
      name: 'Boolean model',
      version: '1.0.0',
      kind: 'object',
      description: 'A boolean model.',
      path: 'models/boolean-model.yaml',
      fields: [
        {
          name: 'enabled',
          type: 'boolean',
          required: true,
          description: 'Enabled.',
          constraints: {},
        },
      ],
    };
    const draft = draftFromObject(booleanModel, { enabled: false });
    expect(draft.mode).toBe('form');
    if (draft.mode !== 'form') {
      return;
    }
    expect(draft.values.enabled).toBe('false');
    expect(JSON.parse(formDraftToJsonText(booleanModel, draft))).toEqual({
      enabled: false,
    });
  });

  it('round-trips a form draft through JSON without dropping unknown fields', () => {
    const draft = draftFromObject(episodeBriefModel, {
      title: 'Short',
      premise: 'A premise',
      lengthMinutes: 5,
      constraints: ['One', 'Two'],
      extraField: 'kept',
    });
    expect(draft.mode).toBe('form');
    if (draft.mode !== 'form') {
      return;
    }
    const json = JSON.parse(formDraftToJsonText(episodeBriefModel, draft));
    expect(json).toEqual({
      title: 'Short',
      premise: 'A premise',
      lengthMinutes: 5,
      constraints: ['One', 'Two'],
      extraField: 'kept',
    });
  });

  it('maps host field validation errors to the model field', () => {
    expect(
      serverInputErrors(
        "Workflow input 'brief': 'title' must be at most 5 characters.",
        baseDetail,
      ),
    ).toEqual({
      'brief.title': 'title must be at most 5 characters.',
    });
    expect(
      serverInputErrors("Workflow input 'brief' is required.", baseDetail),
    ).toEqual({
      brief: "Workflow input 'brief' is required.",
    });
  });
});
