import { defineConfig } from '@playwright/test';

export default defineConfig({
    testDir: './tests/e2e',
    fullyParallel: true,
    forbidOnly: Boolean(process.env.CI),
    retries: process.env.CI ? 1 : 0,
    reporter: 'list',
    use: {
        baseURL: 'https://localhost:5173/ui/',
        ignoreHTTPSErrors: true,
        trace: 'retain-on-failure',
        screenshot: 'only-on-failure',
    },
    webServer: {
        command: 'pnpm run dev',
        url: 'https://localhost:5173/ui/',
        ignoreHTTPSErrors: true,
        reuseExistingServer: false,
        timeout: 60_000,
    },
});
