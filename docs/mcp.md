# Local MCP server

`jcv mcp` exposes the existing visual testing engine over stdio. An MCP client can run named test targets, inspect runs and baselines, view PNG comparison images, ingest capture bundles, and recompare stored candidates. Approve selected snapshots using `jcv approve` or the browser review UI.

## Install and configure

Build and install the CLI as described in the main README, then initialize your project once:

```sh
.visual/tools/jcv init --project checkout --name Checkout --store .visual-store
```

Create `jcv.mcp.json` next to `jcv.json`, or pass an explicit targets file. The repository includes `jcv.mcp.example.json`, which runs the Avalonia sample:

```json
{
  "schemaVersion": 1,
  "targets": [
    {
      "name": "checkout",
      "description": "Capture the checkout visual tests",
      "executable": "dotnet",
      "arguments": ["test", "samples/Avalonia.Sample", "--nologo"],
      "workingDirectory": ".",
      "timeoutSeconds": 600
    }
  ]
}
```

Arguments are passed as individual process arguments, without shell expansion. Executable paths containing a slash and relative working directories resolve against the targets file's directory. Bare executable names resolve through `PATH`. The directory containing the targets file is also the workspace root for bundle imports. Timeout defaults to 600 seconds; valid values are 1–86400. Target names must be unique. An empty target array supports inspection and ingestion without process execution.

Treat target configuration as executable code: configured commands run with the server account's permissions and inherit its environment, including any credentials present there. Tool callers cannot change executable names, arguments, working directories, or environment variables. Configure narrow targets and launch the server with the environment your test runner needs.

Start the server with absolute configuration paths, so the client's working directory does not matter:

```sh
/absolute/path/.visual/tools/jcv mcp --config /absolute/path/jcv.json --targets /absolute/path/jcv.mcp.json
```

The default targets file is `jcv.mcp.json` beside the selected `jcv.json`; an explicitly supplied relative `--targets` path also resolves beside that configuration. Existing `--store` and `--project` overrides work as in other CLI commands. Store paths inside `jcv.json` resolve against that file. MCP requires an existing configuration and registered project.

For clients using the common `mcpServers` configuration shape:

```json
{
  "mcpServers": {
    "jcv": {
      "command": "/absolute/path/.visual/tools/jcv",
      "args": ["mcp", "--config", "/absolute/path/jcv.json", "--targets", "/absolute/path/jcv.mcp.json"]
    }
  }
}
```

Use `jcv.exe` on Windows. For source development, use `dotnet` as the command and pass the built CLI DLL before `mcp`; avoid build commands on the stdio protocol stream. The server listens on no network port. Host logs go to stderr, and test output goes to per-run files.

## Tools

| Tool | Inputs and result |
| --- | --- |
| `list_targets` | Configured names, descriptions, timeouts. |
| `list_projects` | Registered store projects. |
| `list_runs` | Optional `projectId`, `offset`, `limit`; newest-first summaries with counts and explicit `passed`. |
| `get_run` | `runId`, optional `projectId`, `status`, `offset`, `limit`; metadata and snapshot results with full keys. Status is `matched`, `changed`, `new`, or `error`. |
| `get_baseline` | Optional `channel`, `projectId`, `offset`, `limit`; revision metadata and snapshot entries. |
| `get_snapshot_image` | `runId`, `snapshotKey`, optional `kind` (`candidate`, `baseline`, `diff`) and `projectId`; a label and native MCP PNG image content. |
| `start_run` | `target`, optional `channel`, `sourceRevision`, `sourceBranch`; operation/run IDs immediately. Runs use the configured project. |
| `get_operation` | `operationId`; state, elapsed seconds, stdout/stderr tails, and final run summary. |
| `cancel_operation` | `operationId`; requests termination of the process tree. Poll for finalization. |
| `ingest_bundle` | `directory`, optional `channel`; a new run summary in the configured project. |
| `recompare_run` | `runId`, optional `projectId`; a new run summary against the channel's current baseline. |

All metadata tools return structured content and text. Pages default to 50 entries, allow 1–200, and return `total` and nullable `nextOffset`. Projects and channels default to the selected configuration. Missing channels have an empty baseline.

Images are fetched separately and must belong to the specified run and snapshot. Previews retain aspect ratio, fit within 1600 pixels on the longest edge, and are limited to 4 MiB of base64 PNG data. Labels give original and preview dimensions. Pixel bounds and comparisons always describe original images. Original artifacts remain unchanged; use `jcv review` to inspect originals when a preview exceeds the response limit. New snapshots have no baseline or diff image; exact matches with zero changed pixels also omit the diff image.

Bundle imports must remain within the targets file's workspace. Imports reject symbolic links/reparse points, including links inside bundles. Use completed bundles from trusted producers; do not modify their directories concurrently with ingestion.

## Run and review

1. Call `list_targets`, then `start_run` with the chosen target name.
2. Poll `get_operation` with the returned `operationId` until its state is terminal. Only one test process runs at once; inspection and bundle ingestion remain available.
3. Call `get_run` for `new`, `changed`, or `error` results. Use their full snapshot keys with `get_snapshot_image` to inspect candidate, baseline, and diff images.
4. Review and approve externally with `jcv review RUN_ID --config /absolute/path/jcv.json`, or explicitly select keys with `jcv approve` and a reason.
5. Call `recompare_run` to compare the stored candidates against the new baseline, or start the target again to recapture.

`completed` means execution/finalization finished, not that tests passed. Check the returned run's `state`, `testExitCode`, and `passed`. Visual differences are successful tool responses with failing run summaries. Invalid inputs, unknown items, and operational failures are MCP tool errors.

Operation states are `running`, `completed`, `cancelled`, `timedOut`, and `failed`. Logs are stored in `<target-working-directory>/.visual/runs/<run-id>/stdout.log` and `stderr.log`; each polling response includes at most the last 8192 bytes of each, decoded as UTF-8. Full logs remain on disk.

Timeout, cancellation, and graceful shutdown terminate the process tree and attempt to save partial captures as an error run. Baselines are pinned before the child starts, so concurrent external approvals cannot change the comparison target. Execution cancellation is followed by bounded output draining and a separate ten-second finalization budget. If storage/finalization fails, `get_operation` returns `failed` with an error, and captures/logs remain for diagnosis.

Operation tracking exists only for the server session. Completed runs and artifacts persist in the store. Unexpected process termination does not resume operations or guarantee finalization; retained `start.json`, capture bundles, and logs support diagnosis and explicit later ingestion. No baseline changes occur automatically.
