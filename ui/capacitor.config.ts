import type { CapacitorConfig } from '@capacitor/cli';

const config: CapacitorConfig = {
  appId: 'dev.storivara.os',
  appName: 'StoryForge',
  // Built by `npm run build:shell`; contains the connect screen only.
  webDir: 'dist-connect',
  plugins: {
    // The shell probes and then loads the loopback host across origins.
    CapacitorHttp: {
      enabled: true,
    },
  },
  server: {
    androidScheme: 'https',
    // A wildcard lets the host UI receive the Capacitor bridge and CapacitorHttp
    // fetch patch. The StoryForgeNative plugin allows navigation only to the
    // paired host origin and blocks every other http/https navigation.
    allowNavigation: ['*'],
  },
};

export default config;
