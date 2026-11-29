import { defineConfig, devices } from '@playwright/test'

const frontend = 'http://localhost:5173'
const api = 'http://127.0.0.1:49236'

export default defineConfig({
  testDir: './e2e',
  testMatch: 'real-api.smoke.js',
  use: { ...devices['Desktop Chrome'], baseURL: frontend },
  webServer: [
    {
      command: 'node e2e/real-api-server.js',
      url: api + '/.well-known/openid-configuration',
      timeout: 120_000,
    },
    {
      command: 'npm run build -- --outDir dist-e2e && npm run preview -- --outDir dist-e2e --host localhost --port 5173 --strictPort',
      url: frontend,
      timeout: 120_000,
      env: {
        VITE_API_BASE_URL: api,
        VITE_OIDC_AUTHORITY: api,
        VITE_OIDC_CLIENT_ID: 'bibliotheca-web',
        VITE_OIDC_REDIRECT_URI: frontend + '/oidc-callback',
        VITE_OIDC_POST_LOGOUT_REDIRECT_URI: frontend + '/logout-callback',
      },
    },
  ],
})
