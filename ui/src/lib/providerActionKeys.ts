export const providerActionKeys = {
  verify: (providerId: string) => `verify:${providerId}`,
  toggle: (providerId: string) => `toggle:${providerId}`,
  saveCredential: (providerId: string) => `credential-save:${providerId}`,
  removeCredential: (providerId: string) => `credential-remove:${providerId}`,
  saveEndpoint: (providerId: string) => `endpoint:${providerId}`,
  models: (providerId: string) => `models:${providerId}`,
  model: (action: 'load' | 'unload', providerId: string, modelId: string) =>
    `${action}:${providerId}:${modelId}`,
};
