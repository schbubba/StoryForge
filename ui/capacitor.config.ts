import type { CapacitorConfig } from '@capacitor/cli';

const config: CapacitorConfig = {
  appId: 'dev.storivara.os',
  appName: 'StorivaraOS',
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
    allowNavigation: ['127.0.0.1', 'localhost'],
  },
};

export default config;
