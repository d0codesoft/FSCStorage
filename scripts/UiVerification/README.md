# Published web-admin browser verification

This standalone Playwright smoke test uses the real published application, not a component mock. It checks aggregate polling/no overlap/navigation cancellation, UTC chart labels, history/refresh controls, accessible icon actions, exact 0.5 MiB/s persistence, absence of long GUIDs on monitoring, rendered unit suffixes and mobile navigation/layout. It saves sanitized result JSON and three screenshots. It mutates settings only in the harness-created private fixture.

Install the browser test dependency in a separate tools directory (Playwright 1.65.2 was used). No production package reference is added:

```powershell
npm.cmd install --prefix <private-tools-directory> playwright@1.65.2 --no-audit --no-fund
$env:NODE_PATH = '<private-tools-directory>/node_modules'
$env:FSC_BROWSER_PATH = 'C:/Program Files/Google/Chrome/Application/chrome.exe'
```

After building the standalone TransferVerification project, start its existing private UI fixture in another terminal; do not republish the server while it runs:

```powershell
dotnet bin/Release/net11.0/TransferVerification.dll publish/win-x64/scp.filestorage.exe --ui-smoke-hold
```

Pass the printed `UI_FIXTURE_MANIFEST` path to the browser test:

```powershell
node scripts/UiVerification/verify.cjs <private-ui-fixture.json> <private-output-directory>
```

The fixture manifest references a protected Playwright cookie-state file. Never print or commit its contents, credentials, certificates or raw server logs. The test reads that file internally and creates the fixture's stop flag on success/failure. It does not sign into or alter a user-selected service. Chrome was run headlessly on Windows; other browsers/operating systems are not established by the recorded results. Use a suitable Chrome/Edge executable through `FSC_BROWSER_PATH` when needed.

See [recorded browser evidence](../../docs/testing/evidence/ui-20261202/result.json) and [acceptance limits](../../docs/testing/file-transfer-final-report.md).
