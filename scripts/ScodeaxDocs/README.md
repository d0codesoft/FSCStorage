# SCODEAX C# verification

Run the verifier from the repository root with the .NET 11 SDK and Git.

```sh
dotnet run --project scripts/ScodeaxDocs -c Release -- verify
```

The verifier reads tracked and nonignored untracked C# source. Git submodules, generated source, conventional vendor directories, and files with unresolved copyright ownership are excluded. Reports include non-public declarations and use Git-relative paths. Release compiler inputs provide project-aware symbol resolution when available. Files outside the compiler inputs use a standalone .NET context. Restore relevant projects before verification to make project references available.

The structural checks cover copyright headers, XML syntax, summaries, parameters, generic parameters, return values, inherited contracts, and known placeholder text. Review the documentation against the implementation to confirm its meaning.

| Command | Purpose |
| --- | --- |
| `inventory` | List discovery, exclusion, and copyright counts. |
| `normalize-headers` | Insert absent headers in eligible files. Review conflicting or ambiguous headers manually. |
| `snapshot <directory>` | Save original source bytes to an empty directory outside the repository before editing. |
| `preserve <directory>` | Compare original source with the working tree and list added files separately. |

The preservation check compares Roslyn tokens, directives, disabled source, non-comment physical lines, encoding, and trailing newlines. It compares excluded files byte for byte. It also counts newly added ordinary comments in baseline files.

Pass `--root <directory>` to check another Git working tree. Exit code 0 indicates success, 1 indicates violations, and 2 indicates an invocation or input error.
