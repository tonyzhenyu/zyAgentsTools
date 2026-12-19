# SnapDev 0.1.0

A standalone .NET 10 Windows CLI and local MCP server. The two transports call the same engine. This project has no product project references and imports neither the parent repository's Directory.Build files nor its central package settings. The project references the Roslyn compiler assemblies distributed with the selected .NET SDK. It never evaluates the target's MSBuild files. This preview ships as source. Build the standalone project with the .NET 10 SDK before deployment.

## Deployment boundary

Use the .NET 10 SDK on Windows with the standard Roslyn layout. The project entry point is [SnapDev.csproj](SnapDev.csproj). Keep build and installation under owner control. Do not add this project to a consuming solution. No automatic installation, enablement, policy changes or grant creation occur. The distribution's SnapDev.json describes intended capabilities. Its enabled flag is informational for the integrating host, not a runtime authorization switch.

After an authorized installation, launch the executable directly with argument `mcp` for stdio or select a CLI verb. The host sets `SNAPDEV_GRANT` to an absolute path to a trusted UTF-8 JSON file outside the working tree. Without a grant, no workspace operation is available. Use a dedicated private directory for this file and its adjacent lock and state files. Never give an untrusted client the ability to replace the grant, select another process environment, or edit the state directory. A user with arbitrary shell access under the host account can bypass this policy.

If the grant directory is read-only, the trusted host may set `SNAPDEV_STATE_DIR` to an existing private, non-linked directory. Prefer storage outside the checkout. Only an explicitly provisioned subdirectory of the excluded `.tools/` tree may be used inside a workspace. The host must keep storage inaccessible to clients and use the same directory across all invocations of a grant. Changing storage loses budget and idempotency history. Never put credentials in the ledger. A denied lock returns STATE_ACCESS_DENIED.

### Grant contract

The following is a field reference. The host supplies the actual values. No sample grants ship with the project.

| Field | Meaning |
|---|---|
| root | Absolute canonical local drive path of the primary checkout, without trailing separator |
| taskId, principal, epoch | Nonempty task and caller identifiers, positive integer authorization generation |
| expires | ISO 8601 UTC expiry |
| read | Exact list of 1–512 relative paths with forward slashes and matching case. No directories, globs or hidden components. Include known paths for additions and deletions. |
| write | Required array, empty by default in a read-only deployment. Every path must occur in read. |
| paused | Optional boolean. Set true to deny further calls. |
| exclusive | Optional boolean, default false. A trusted host assertion of a real exclusive checkout lease. |
| metadata | Optional boolean. Disclose local main branch and loose HEAD information. |
| baseline | Optional object with head and tracked. The latter maps all tracked paths in the grant to SHA-256 hex digests of their checkout-form HEAD bytes. Requires metadata. |
| semantic | Optional boolean. Permit in-memory C# source binding in this scope. |
| calls, output | Optional total calls and estimated response units for this grant. Defaults 8 and 6000. |

Use one immutable grant per assignment. Retain the same private directory and exact grant for successive CLI calls. Replace the grant atomically to pause or revoke. For reassignment issue a new epoch and restart the MCP process. Never renew a grant merely to bypass a limit. Drain active writes before handing the workspace to a person. A pause arriving after the last permission check cannot recall an in-progress filesystem operation.

Each invocation reads only named files to check versions, up to 1 MiB per file and 16 MiB total. Choose a small task scope. Absent paths are permitted. Unreadable files, unsafe paths, NTFS alternate streams, hard links, reparse points and unsupported encodings can block the scope. Do not include any secrets or private data. Filename exclusions are defense in depth. Keep the directory structure stable during calls.

## Tool reference

CLI form: `snapdev <verb> --json-in - --json`. Send one JSON object on standard input and close the stream. Standard output is one JSON result. Status accepts an empty object. The examples below show argument shapes with placeholder IDs, not commands to execute. CLI exit codes are 0 success, 2 invalid request, 3 denied, 4 stale or conflict, 5 unavailable or over budget, 6 other failure.

MCP form: `snapdev mcp`. Use newline-delimited JSON-RPC over stdio. Initialize with 2025-11-25 or 2025-06-18, send notifications/initialized, then tools/list or tools/call. A read-only grant omits code_patch from discovery. Calls are synchronous and serialized. The host should forward either structuredContent or the compatibility text block once. No HTTP listener, external shell, worker jobs, or network requests.

| MCP / CLI | Arguments | Result |
|---|---|---|
| code_find / find | `{"query":"CaptureAsync","kind":"method","limit":4}` | C# declaration IDs, signatures, paths, lines and versions. Use mode literal for other languages. |
| code_read / read | `{"path":"src/Capture.cs","view":"lines","range":[41,42]}` | UTF-8 text, revision and spanId. Alternatively pass symbolId alone for its declaration, or use view signature. A path alone requests a C# outline. |
| code_references / refs | `{"symbolId":"<id>","relation":"calls","groupBy":"file"}` | Bound references in granted source. For text candidates explicitly request accuracy candidates and relation all. |
| code_patch / patch | `{"path":"src/Capture.cs","expectedRevision":"<rev>","edits":[{"op":"replace","spanId":"<span>","text":"<replacement>"}]}` | Default preview returns proposed revision and line counts. For authorized writes add mode apply and a unique requestId. |
| project_changes / changes | `{"since":"<snapshot>","detail":"files"}` | Changes to granted files since the selected snapshot. Optional paths filter, detail symbols or hunks. |
| project_status / status | `{"includePaths":true}` | Task-visible versions, grant mode, snapshot, optional metadata. Unknown counts remain null. |

The CLI uses the same closed input schemas as MCP. Only pass ifKnownRevision when the caller still has the same content selection. Read line numbers start at one and include both endpoints. A span includes whole returned lines except the final line break. Insertions use insertBefore or insertAfter and must supply any desired separating newline. Patch eligibility is limited to explicitly granted C#, XAML, HLSL and Python production paths. Never grant tool, policy, dependency, script, test or generated paths.

### Operational guarantees and limitations

- Every successful result contains ok, snapshot, data and meta. Supply the same arguments plus meta.nextCursor to continue a truncated read. Changed snapshots invalidate cursors. Partial means evidence is incomplete even if no further pages exist. An error contains ok=false and error.code. Do not fall back to a shell.
- The response estimator charges one unit per two serialized UTF-8 bytes, rounded up. It covers the engine envelope once, excluding MCP framing, schemas, input, context and reasoning. It is not an exact tokenizer. The host must enforce actual model and billing limits. Default tool budgets follow the six manifest targets. Request maxTokens up to 2000 for a larger read. Oversized single items fail instead of being split into unsafe fragments.
- C# declarations use Roslyn syntax. Semantic references bind only granted source and the runtime core library, without restoring dependencies or emitting assemblies. Results are partial, especially for overloaded, generated, dynamic, conditional and cross-project code. Candidate mode gives text locations, including possible declarations and comments.
- Snapshot and span metadata survive across processes. Source does not persist in the ledger. One running MCP process may retain previous text in bounded memory. Symbols and hunks use one enclosing change interval per file, including intervening unchanged lines. Without prior text the tool returns file-level changes marked partial. A recorded write identifies matching versions only, never an author.
- Git metadata is limited to a primary checkout with a regular .git directory and a main HEAD. Packed references may leave the commit unknown. Modified and untracked counts require a matching trusted baseline and refer to the assigned paths relative to HEAD. They do not describe staging, ignored files or index conflicts. No Git command or external filter runs.
- Apply requires a main checkout, write allowlist, current version, matching spans and an actual exclusive lease maintained by the host. The exclusive flag alone cannot prevent external renames or simultaneous human edits. Without that guarantee use preview only. No multi-file transactions. A same-directory replacement file is needed during authorized apply. Existing UTF-8 BOM and consistent newline style are preserved. No application launch or verification follows edits.
- Before committing, the engine persists request intent, checks the grant and revision again, and uses Windows file replacement. Repeating a completed request ID with identical arguments returns its recorded result. On OUTCOME_UNKNOWN, stop and inspect the current versions. Do not assign another request ID to retry blindly. The host owns private state retention after expiry.
