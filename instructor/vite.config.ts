import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'
import { viteStaticCopy } from 'vite-plugin-static-copy'

// Cesium's workers and assets are served locally (air-gapped, no Cesium ion).
// index.html sets window.CESIUM_BASE_URL to match `cesiumBaseUrl`.
const cesiumSource = 'node_modules/cesium/Build/Cesium'
const cesiumBaseUrl = 'cesium'
const host = 'http://localhost:5080'

export default defineConfig({
  plugins: [
    react(),
    viteStaticCopy({
      targets: ['Workers', 'ThirdParty', 'Assets', 'Widgets'].map((dir) => ({
        src: `${cesiumSource}/${dir}`,
        dest: cesiumBaseUrl,
        rename: { stripBase: 4 }, // drop node_modules/cesium/Build/Cesium
      })),
    }),
  ],
  build: {
    // The host serves the built app.
    outDir: '../host/UavTrainer.Host/wwwroot',
    emptyOutDir: true,
  },
  server: {
    proxy: {
      '/api': host,
      '/hubs': { target: host, ws: true },
      '/tiles': host,
    },
  },
})
