import { request } from '../http';

import { post } from './shared';

export type DefinitionSummary = {
  organizationId: string;
  definitionKind: string;
  typeKey: string;
  version: number;
  label: string;
  description?: string | null;
  state: string;
  createdAt: string;
  updatedAt: string;
  publishedAt?: string | null;
  disabledAt?: string | null;
};

export type OperationsFieldItems = {
  type: string;
  enumValues?: string[] | null;
};

export type OperationsFieldDefinition = {
  name: string;
  type: string;
  required?: boolean;
  searchable?: boolean;
  sensitivity?: string | null;
  items?: OperationsFieldItems | null;
  enumValues?: string[] | null;
  minLength?: number | null;
  maxLength?: number | null;
  min?: number | null;
  max?: number | null;
  referenceType?: string | null;
  referenceTypeKey?: string | null;
};

export type RecordTypeDefinition = DefinitionSummary & {
  schema: {
    initialState: string;
    states: string[];
    fields: OperationsFieldDefinition[];
  };
};

export type DefinitionSample = {
  sampleKey: string;
  version: string;
  title?: string | null;
};

export type ImportedDefinition = {
  typeKey: string;
  version: number;
  state: string;
  reused: boolean;
};

export type DefinitionImportResult = {
  sampleKey: string;
  version: string;
  operationTypes: ImportedDefinition[];
  recordTypes: ImportedDefinition[];
};

export const definitionsApi = {
  definitionSamples: () =>
    request<{ samples: DefinitionSample[] }>('/api/operations/definition-samples'),

  importDefinitionSample: (sampleKey: string, version: string) =>
    post<DefinitionImportResult>(
      '/api/operations/definition-samples/import',
      { sampleKey, version },
      'definition-sample',
    ),
};
