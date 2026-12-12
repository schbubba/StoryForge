import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// The Capacitor shell bundles only the connect screen. The host serves the
// full UI after the WebView navigates to the host origin.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: 'dist-connect',
    rollupOptions: {
      input: 'connect.html',
    },
  },
});
