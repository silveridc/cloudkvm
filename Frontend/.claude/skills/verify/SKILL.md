---
name: verify
description: Drive KvmControl's built Semi management UI in Chromium and capture screenshots with isolated API fixtures.
---

Run from the repository root with Node.js 22.12+:

```powershell
npm --prefix Frontend ci
npm --prefix Frontend exec -- playwright install chromium
npm --prefix Frontend run build
npm --prefix Frontend test
```

Skip dependency/browser installation when already available. The build is setup; `scripts/verify.mjs` performs runtime observation by starting an HTTPS Vite preview on a random loopback port and driving the rendered production UI with Chromium. It closes the browser and preview in `finally`.

The script intercepts management API and noVNC destinations and blocks other requests. It also verifies default-disabled adoption, explicit administrator previews/typed configuration-only and full consent, upgrades, retained-storage reasons and fingerprint conflicts, UUID/fingerprint and idempotent submission, omitted/null disks, config-only power/CPU/memory without delete/resize/VNC, full-adopted capabilities and default-preserve deletion, and no adoption requests by operators/readers. Existing coverage includes account login, restored sessions, resource CRUD/revision conflicts, node token omission/checks, inventory/catalog behavior, account scopes and audit cursor pages, plus missing metrics, partial live retries, untouched config, absolute disk capacity, VNC popup token isolation, idempotency, operation bookmarks/cursors, themes, compact mobile navigation and session expiry. Never point these fixtures at live VM mutation endpoints.

Read `Frontend/test-results/browser/report.json`, then inspect the screenshots in that directory. A successful exit alone is insufficient when visual layout changed. Screenshots use `animations: 'disabled'` to capture settled side sheets. Semi checkbox labels are reliable click targets; the decorative span overlays the native input. `InputNumber` IDs are on the input itself, not a wrapper. Select `onChange` can arrive after closing animation; mutation form choices use `onSelect`.

For real Control integration, deploy with `npm --prefix Frontend run deploy`, configure `Database__Provider=MySql|PostgreSql` and the matching `ConnectionStrings__MySql` / `ConnectionStrings__PostgreSql` for an isolated database, a persistent test `DataProtection__KeyDirectory`, and initial `Access__BootstrapUserName` / `Access__BootstrapPassword`. Start Control separately in Development on a free HTTPS port with an available development certificate; use a separate output copy if source builds must continue on Windows. Confirm `/ui/` redirects to `index.html`, HTML is `no-store`, missing credentials return 401, auth/me returns the current actor, and scoped readers cannot mutate or access other nodes. Validate CRUD/revisions only in disposable directories/accounts. Keep the existing Sentry configuration. Stop only processes started for verification.

Fixture-based UI success does not establish Redis, Linux/libvirt/networking, or end-to-end VNC transport success. Report those as unverified unless exercised against an authorized disposable host.
