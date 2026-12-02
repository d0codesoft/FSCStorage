# Runtime transfer settings

Administrators using web authentication can GET and PUT `/ui-api/settings/file-transfer`. API tokens cannot access this admin endpoint. Mutating requests retain the existing same-origin protection. The GET response contains `settings`, `defaults`, `constraints`, `persistedRevision`, `appliedRevision`, `status` and nullable `publicationError`.

PUT requires `{ "expectedRevision": <GET revision>, "settings": <complete GET settings object> }`. Every field is mandatory: maximum concurrent uploads/downloads; upload/download bytes per second; multipart minimum/maximum part bytes; cleanup enabled; completed task and multipart session retention days; invariant `c`-format cleanup initial delay/interval; default log level. Bandwidth and part sizes are canonical integer byte counts. Never round byte values through floating-point display units.

The server validates the complete request before writing anything. SQLite compares the expected revision, writes all 12 managed values, and increments the revision in one transaction. A stale revision returns 409 with the current full snapshot. Keep the user's draft and require an explicit reload or reapply. Generic `/ui-api/system-settings/{name}` writes to these managed keys return 400, including attempts to update only one member of a coupled multipart pair.

A serialized singleton publishes only newer persisted revisions. Success means the committed configuration has been applied. A publication failure returns 503 with the committed snapshot marked `Pending`; it is not a rollback or an invitation to blindly resubmit. GET and the background reconciliation worker retry publication, and startup loads the persisted snapshot. Persisted/applied revision mismatch remains observable. Invalid stored values fail startup explicitly and are not replaced by defaults.

Schema V9 adds revision metadata without rewriting existing setting strings. Missing defaults are inserted together transactionally and advance the revision once. Existing unrelated setting rows remain intact. Identical saves still participate in optimistic concurrency, but do not replace limiter state or replenish budgets.

`constraints` is authoritative: concurrency 1–Int32.MaxValue; bandwidth 1–Int64.MaxValue B/s; positive multipart sizes with minimum no greater than maximum and room for request framing; retention and Task.Delay bounds; defined log levels. The Web Admin obtains these constraints and defaults from GET. Its exact decimal unit editor supports B/s, KiB/s, MiB/s and GiB/s, retains every canonical byte during switching, rejects fractional bytes, and preserves dirty values on conflict. A save guard prevents duplicate submissions.

Authenticated upload clients can GET `/api/multipart/capabilities` with write permission to obtain effective `minPartSizeBytes`, `maxPartSizeBytes`, `maxParts`, and `maxSingleFileBytes`. CLI part selection uses this response, including the maximum part-count constraint, rather than hardcoded default sizes.

Evidence: [real HTTPS P2 checkpoint](../testing/evidence/transfer-p2-checkpoint-20261202.json), `FileTransferSettingsPersistenceTests`, `SettingsEditorTests`, `SettingsUnitConversionTests`, `MultipartCapabilitySelectionTests` and `TransferClientRetryTests`. This checkpoint includes actual process restart with unchanged persisted and applied revisions.
