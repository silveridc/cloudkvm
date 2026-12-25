import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';
import basicSsl from '@vitejs/plugin-basic-ssl';

export default defineConfig(({ mode }) => {
    const env = loadEnv(mode, process.cwd(), '');
    const target = env.KVM_CONTROL_URL || 'https://localhost:7075';
    const proxy = { target, secure: env.KVM_PROXY_INSECURE !== 'true', changeOrigin: false };
    return {
        base: '/ui/',
        plugins: [react(), tailwindcss(), basicSsl()],
        server: {
            port: 5173,
            strictPort: true,
            proxy: {
                '/api/v1/admin': proxy,
                '/noVNC': proxy,
                // Preserve the browser origin and host for the console's same-origin check.
                '/api/v1/consoles': { ...proxy, ws: true },
            },
        },
        build: {
            outDir: 'dist',
            sourcemap: false,
            rolldownOptions: {
                output: {
                    codeSplitting: {
                        groups: [
                            { name: 'semi-core', test: id => id.includes('/_base/') || id.includes('/semi-foundation/') },
                            { name: 'semi-select', test: id => /\/(select)(\/|$)/.test(id) },
                            { name: 'semi-overlays', test: id => /\/(modal|sideSheet|tooltip|popover)(\/|$)/.test(id) },
                            { name: 'semi-data', test: id => /\/(table|pagination|spin)(\/|$)/.test(id) },
                            { name: 'semi-inputs', test: id => /\/(input|inputNumber|checkbox|button|banner|tag)(\/|$)/.test(id) },
                            { name: 'semi-icons', test: id => id.includes('/@douyinfe/semi-icons/') },
                            { name: 'echarts', test: id => id.includes('/echarts/') || id.includes('/zrender/') },
                        ],
                    },
                },
            },
        },
    };
});
