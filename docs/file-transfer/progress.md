# File-transfer implementation ledger

Specification: [complete request](specification.md). Plan: [implementation stages](../superpowers/plans/2026-12-02-file-transfer-control.md). Acceptance: [final report](../testing/file-transfer-final-report.md).

Branch: feat/streaming-transfer-control. No push or merge. Repository operations require git -c safe.directory=E:/project_net/FSCStorage.

## Stage commits

- f44962d — inherited .NET 11, security, TLS/secrets, multipart and UI baseline; independently retested 198 passed / 1 Linux skip.
- 3f3e146 — phase 0 specification, plan and reproducible baseline.
- f2527f8 — P1 stable admission, monotonic prepaid budgets, bounded streaming HTTP; 293 passed / 1 skip; 11 real HTTPS scenarios.
- 3df2916 — P2 atomic 12-field CAS/revisions, exact UI units and client contracts; 353 passed / 1 skip; 8 real HTTPS/SQLite/restart scenarios.
- ef86b6e — P3 single-pass stages, verified merge, transactional links/refcounts, schema 10 and durable recovery; 421 passed / 1 skip; 13 real HTTPS scenarios and matched staging benchmark.
- P4 is the commit containing the final report: meters/sampler/health/admin charts, actual HTTPS/proxy/stress/browser/deployment evidence, installer dependency ordering and final review fixes.

## Final implementation and review

One fresh-context independent review was completed. Its eight important findings were verified and fixed in one focused pass: observer exceptions, premature retryable-session purge, non-atomic cross-volume move, filesystem permission retry classification, disabled cleanup spin/minimum interval, transactional tenant usage, authoritative dedup path and mounted-directory free-space probing. Paused copy/failure/cancellation tests plus actual native H: to E: publication prove the destination-sibling fallback. Final browser verification reproduced and fixed the UTC-axis double conversion and explicit Razor unit suffix rendering.

Final full tests after the UTC correction: 501 passed, 0 failed, 2 Linux-only skips (503 total). The later suffix markup adjustment is covered by the final browser run and full build. Full required build reaches only WIX7015, with zero compiler/analyzer warnings. Linux self-contained cross-publish succeeds; Linux execution is not available.

The final operational bundle is frozen at the last required build. Network and browser verification use that published win-x64 directory without subsequent mutation. Historical pre-review and pre-UI-fix evidence remains explicitly archived. Exact final totals/rates/hashes are authoritative in the final report and top-level evidence JSON files, not in earlier commentary.

## Decisions and limits

- Scope is one application process. No cluster-wide budget or multi-writer storage safety is claimed.
- Prepaid unused grants remain charged; payload, HTTP body, grants, staging, hash, merge and commit bytes are separate domains.
- One 256 KiB pooled staging buffer, 4096-byte sample, 16 KiB upload reads, 64 KiB maximum grants/download writes. Histories/queues/timers are bounded; no per-update retired limiter accumulation.
- Benchmark medians: original copy+hash 0.904944 s and 2,313,360 allocated bytes; actual stage 0.897468 s and 225,904 bytes for 256 MiB. Logical reads 2N to N. No physical-I/O or isolated process-memory gain is claimed.
- Historical baseline/P1 temporary sampling omitted DataPath temporary files. Later sampling includes them. A zero owned-stage gauge is not proof of an empty filesystem.
- WiX 7.0.1 OSMF EULA acceptance is not authorized and is not supplied. Do not suppress/downgrade the installer to hide WIX7015. MSI/install/upgrade/uninstall and supported-platform/service lifecycle are NO-GO until actually verified.
- Windows token is not elevated; WSL has no installed Linux distribution; no exposed container/VM CLI. Cross-publish is not Linux runtime evidence.
- Credentials, cookies, certificates and raw private server logs remain outside the repository. Only sanitized evidence is committed.
- Run main repository build/test/publish sequentially because shared bin/obj paths collide. Isolated source-linked tools are independent. Implementation and evidence export are complete; all fixture processes are stopped. Final published-bundle results: 28 direct HTTPS, 7 proxy and 11 browser checks passed. The P4 commit contains the final report and sanitized evidence.
