import type { BuilderDraft } from '../../api/workflowBuilderApi';
import type {
  WorkflowContracts,
  WorkflowModel,
  WorkflowStep,
  WorkflowStepType,
} from '../../lib/workflowBuilder';

export function makeModels(): WorkflowModel[] {
  return [
    {
      id: 'request',
      name: 'Request',
      version: '1.0.0',
      kind: 'object',
      description: 'The brief supplied to the step.',
      path: 'models/request.yaml',
      fields: [
        {
          name: 'topic',
          type: 'string',
          required: true,
          description: 'What the output should cover.',
          constraints: {},
        },
      ],
    },
    {
      id: 'response',
      name: 'Response text',
      version: '1.0.0',
      kind: 'text',
      description: 'Generated text.',
      path: 'models/response.yaml',
      fields: [],
    },
    {
      id: 'media',
      name: 'Media',
      version: '1.0.0',
      kind: 'binary',
      description: 'Rendered media.',
      path: 'models/media.yaml',
      fields: [],
    },
  ];
}

const stepTypes: WorkflowStepType[] = [
  {
    id: 'text.generate',
    version: '1.0.0',
    purpose: 'Generate text',
    description: 'Generates text from a template.',
    inputs: [
      {
        name: 'request',
        kind: 'object',
        required: true,
        description: 'The request data for the template.',
      },
      {
        name: 'context',
        kind: 'text',
        required: false,
        description: 'Optional extra context.',
      },
    ],
    outputs: [
      {
        name: 'text',
        kind: 'text',
        required: true,
        description: 'Generated text.',
      },
    ],
    configuration: [
      {
        name: 'instruction',
        type: 'string',
        required: true,
        description: 'Instruction for the model.',
        default: null,
        minimum: null,
        maximum: null,
      },
      {
        name: 'template',
        type: 'string',
        required: true,
        description: 'Prompt template with placeholders.',
        default: null,
        minimum: null,
        maximum: null,
      },
      {
        name: 'format',
        type: 'string',
        required: false,
        description: 'Expected response format: json or text.',
        default: 'text',
        minimum: null,
        maximum: null,
      },
      {
        name: 'maxTokens',
        type: 'integer',
        required: false,
        description: 'Maximum tokens in the response.',
        default: '1024',
        minimum: 256,
        maximum: 65536,
      },
    ],
    execution: { runtime: 'python', capabilities: ['text-generation'] },
    validation: [
      {
        id: 'template-placeholders',
        description: 'Template placeholders must name an input or config value.',
      },
    ],
    serviceKindPrefix: 'inference',
    operation: 'chat',
    templateNames: ['instruction'],
  },
  {
    id: 'media.render',
    version: '1.0.0',
    purpose: 'Render media',
    description: 'Renders media from a prompt.',
    inputs: [
      {
        name: 'request',
        kind: 'object',
        required: true,
        description: 'The request data for rendering.',
      },
      {
        name: 'style',
        kind: 'text',
        required: false,
        description: 'Optional style text.',
      },
    ],
    outputs: [
      {
        name: 'media',
        kind: 'binary',
        required: true,
        description: 'Rendered media.',
      },
      {
        name: 'preview',
        kind: 'text',
        required: false,
        description: 'Optional preview text.',
      },
      {
        name: 'poster',
        kind: 'text',
        required: false,
        description: 'Optional poster text.',
      },
    ],
    configuration: [
      {
        name: 'prompt',
        type: 'string',
        required: true,
        description: 'Prompt for the renderer.',
        default: null,
        minimum: null,
        maximum: null,
      },
    ],
    execution: { runtime: 'python', capabilities: ['media-generation'] },
    validation: [],
    serviceKindPrefix: null,
    operation: null,
    templateNames: [],
  },
  {
    id: 'text.analyze',
    version: '1.0.0',
    purpose: 'Analyze text',
    description: 'Analyzes text input.',
    inputs: [
      {
        name: 'request',
        kind: 'text',
        required: true,
        description: 'The text to analyze.',
      },
    ],
    outputs: [
      {
        name: 'summary',
        kind: 'text',
        required: true,
        description: 'Analysis summary.',
      },
    ],
    configuration: [
      {
        name: 'instruction',
        type: 'string',
        required: true,
        description: 'Instruction for the analysis.',
        default: null,
        minimum: null,
        maximum: null,
      },
    ],
    execution: { runtime: 'python', capabilities: ['text-generation'] },
    validation: [],
    serviceKindPrefix: null,
    operation: null,
    templateNames: [],
  },
];

export const contracts: WorkflowContracts = {
  stepTypes,
  capabilities: [
    {
      id: 'text-generation',
      version: '1.0.0',
      description: 'Text generation through a provider or connection.',
    },
    {
      id: 'media-generation',
      version: '1.0.0',
      description: 'Media generation through a provider or connection.',
    },
  ],
};

export function makeStep(overrides: Partial<WorkflowStep> = {}): WorkflowStep {
  return {
    id: 'generate',
    type: 'text.generate',
    version: '1.0.0',
    description: 'Generate the response from the brief.',
    metadata: {},
    configuration: {
      instruction: 'Write a clear response.',
      template: '{{instruction}}\n\nBrief:\n{{request}}',
      format: 'text',
    },
    inputs: [
      {
        name: 'request',
        model: 'models/request.yaml',
        from: 'inputs.brief',
      },
    ],
    outputs: [{ name: 'text', model: 'models/response.yaml' }],
    dependsOn: [],
    when: null,
    ...overrides,
  };
}

export function makeSecondStep(
  overrides: Partial<WorkflowStep> = {},
): WorkflowStep {
  return {
    id: 'fetch',
    type: 'text.generate',
    version: '1.0.0',
    description: 'Fetch source data.',
    metadata: {},
    configuration: {},
    inputs: [],
    outputs: [{ name: 'data', model: 'models/request.yaml' }],
    dependsOn: [],
    when: null,
    ...overrides,
  };
}

export function makeDraft(
  overrides: Partial<BuilderDraft> = {},
): BuilderDraft {
  return {
    draftId: 'draft-0123456789abcdef',
    schema: 'storyforge.workflow/v2',
    id: 'text-workflow',
    name: 'Text workflow',
    version: '1.0.0',
    description: 'Generates a text response from a short brief.',
    category: 'general',
    subcategory: null,
    metadata: {},
    requiredCapabilities: ['text-generation@1.0.0'],
    inputs: [
      {
        name: 'brief',
        model: 'models/request.yaml',
        required: true,
        description: 'The brief for the generated text.',
      },
    ],
    outputs: [
      { name: 'text', model: 'models/response.yaml', from: 'generate.text' },
    ],
    models: makeModels(),
    steps: [makeStep()],
    createdAt: '2026-12-19T00:00:00Z',
    updatedAt: '2026-12-19T00:00:00Z',
    publishedVersions: [],
    ...overrides,
  };
}
