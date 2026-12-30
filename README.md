# Jc.Visual

Central visual regression testing for Avalonia and any tool that can produce PNG screenshots.

The first release provides an Avalonia capture SDK, shared filesystem store, comparison engine, .NET CLI, browser review with selected approvals, and portable HTML reports. Baselines belong to named store channels rather than individual test repositories. The HTTP service is specified and exercised by an executable protocol fixture; production remote hosting is phase two.

## Build and try it

Targets `.NET 10` (built with the `.NET 11` SDK via `global.json`). The Avalonia adapter targets Avalonia `11.x` (see [Jc.Visual.Avalonia.csproj](src/Jc.Visual.Avalonia/Jc.Visual.Avalonia.csproj) for the pinned version).

```sh
dotnet build Jc.Visual.sln
dotnet test Jc.Visual.sln
node --test tests/review.test.cjs # optional Node 22 UI regression checks
dotnet pack src/Jc.Visual.Cli -c Release -o artifacts/packages
dotnet tool install --tool-path .visual/tools --add-source artifacts/packages Jc.Visual.Cli
```

Use `.visual/tools/jcv` (or `.visual/tools/jcv.exe` on Windows) for these commands. Alternatively prefix each command with `dotnet run --project src/Jc.Visual.Cli --`.

```sh
.visual/tools/jcv init --project checkout --name "Checkout" --store .visual-store
.visual/tools/jcv run -- dotnet test samples/Avalonia.Sample
# Exit 1 is expected: the first eight snapshots need approval.
.visual/tools/jcv review
# Inspect the images, select snapshots, supply a reason, and approve.
.visual/tools/jcv run -- dotnet test samples/Avalonia.Sample
# Exit 0: all eight checkpoints match the approved baseline.
```

The sample exercises two themes, two widths, and before/after checkpoints using keyboard input. It bundles Inter fonts and includes their renderer/font profile in snapshot identity. Direct `dotnet test` checks the tests and capture helper; `jcv run` is the visual comparison gate.

The review server binds to `127.0.0.1` on an available port. Use `--port 5080 --no-open` for a predictable URL without launching a browser. Stop it with Ctrl+C.

For a guided end-to-end demo, run `node samples/Review.Demo/demo.mjs start`, then `node samples/Review.Demo/demo.mjs review`. The [illustrated walkthrough](docs/demo.md) covers setting and selectively updating a baseline, cancelling approval, leaving regressions unapproved, fixing and recapturing, stale approvals, and failed-test restrictions. It uses a fresh isolated demo store and real Avalonia screenshots.

### Installing published packages

Tagged releases (`v*`) publish `Jc.Visual.Core`, `Jc.Visual.Storage.FileSystem`, `Jc.Visual.Avalonia`, and `Jc.Visual.Cli` to [NuGet.org](https://www.nuget.org/) and attach the `.nupkg` files to the corresponding GitHub Release — no custom `nuget.config` is needed. Reference `Jc.Visual.Avalonia` (or `Jc.Visual.Core`) in your test project, and install the CLI as a local tool:

```sh
dotnet new tool-manifest
dotnet tool install Jc.Visual.Cli --version <VERSION>
dotnet jcv init --project my-app --name "My App"
```

## Capture from existing tests

Configure your test application using `.UseSkia().UseHeadless(new() { UseHeadlessDrawing = false })` and your real styles/resources. Run capture on the Avalonia UI dispatcher, using a compatible Avalonia test-runner attribute or `HeadlessUnitTestSession.GetOrStartForAssembly(...).Dispatch(...)` with an assembly-level `AvaloniaTestApplication` attribute as in the sample. Keep the cached session alive for the test process; dispatches still isolate each test's application, and reusing the session avoids Avalonia 11's startup/disposal race.

```csharp
await VisualCapture.CaptureAsync(window, "checkout/confirmed", new CaptureOptions
{
    Width = 800,
    Height = 600,
    Theme = "dark",
    RenderProfile = "app-fonts-avalonia11-skia2-v1",
    Ready = async cancellation => await viewModel.WaitForLoadedAsync(cancellation)
});
```

`jcv run` supplies `JCV_BUNDLE`, `JCV_SUITE`, `JCV_RENDER_PROFILE`, and `JCV_POLICY` to the child process. Explicit capture options override these defaults. `Ready` has a configurable ten-second default timeout. Capture once the application has reached a deterministic state: freeze clocks/data, disable animations/carets where appropriate (use `DisableTransitions = true` in `CaptureOptions` to clear and restore transitions during capture, or call `VisualCapture.DisableTransitions(window)` before interacting with a window), bundle fonts, and wait for actual readiness rather than sleeping. The helper sets culture/theme and restores them afterward. It closes only windows it creates to host standalone controls.

Avalonia 11 headless currently renders at 1x in this adapter. Unsupported scale requests fail explicitly; viewport and theme variants are supported. Capture cannot validate native window decorations, native embedded views, desktop compositor behaviour, or platform input integration. Use separate rendering profiles/baselines for different OS/architecture/font/renderer environments, and prefer coarse rendering-stack epochs (such as `app-fonts-avalonia11-skia2-v1`) over patch versions so routine dependency updates don't churn snapshot keys.

## Central store and baseline workflow

`jcv init` writes `jcv.json` and registers a stable project ID. Without `--store`, it uses the OS local-application-data directory under `Jc.Visual/store`, shared by your projects. For team use, choose a trusted shared mount that supports exclusive file locks and atomic rename. Each application can have its own configuration pointing to that store; `jcv review --store PATH` browses all registered projects.

Configuration contains no credentials. `--config`, `--project`, and `--store` override defaults. Paths explicitly passed with `--store` resolve from the current directory; relative store paths inside configuration resolve from the configuration's directory. Initialization records an absolute store path; change it or override it for other machines.

```sh
jcv projects
jcv runs --project checkout
jcv approve RUN_ID --snapshot SNAPSHOT_KEY --snapshot ANOTHER_KEY --reason "New checkout design"
jcv recompare RUN_ID
jcv baseline fork --from main --to feature/redesign --reason "Start redesign"
jcv run --channel feature/redesign -- dotnet test path/to/tests.csproj
jcv baseline remove --channel main --expected-revision REVISION_ID --snapshot KEY --reason "Screen retired"
jcv report RUN_ID --output artifacts/review
```

Run output includes full snapshot keys. The review UI shows IDs, variants, policies, differences, error states, and approval history. Compare side by side, overlay with adjustable opacity, or view highlighted differences. Portable reports include their images and remain read-only without access to the store.

Runs pin one baseline revision before executing tests. Approval updates only selected snapshots, creates an immutable revision, and conditionally advances the channel. If another reviewer advances the channel, approval returns a conflict: use `recompare` to create a new run from the stored candidates against the current baseline. Approval never changes historical results. Actor names in the trusted file store are informational, not authenticated identities.

New snapshots fail until explicitly approved. A missing channel means an empty initial baseline; no other channel is used as a fallback. Filtered test runs never delete absent snapshots. Retire them explicitly. Failed tests, empty runs, invalid captures and partially collected bundles produce error runs and cannot be approved. Process exit codes and captured artifacts are retained; Ctrl+C terminates the child process tree and attempts to persist its partial captures.

Exit codes: **0** all matched; **1** new/changed snapshots; **2** execution, capture, configuration, or storage error. The child's original exit code is stored in the run manifest.

## Framework-neutral capture bundles

See [docs/bundles.md](docs/bundles.md) for the versioned PNG/JSON interchange. A browser, mobile runner, or other UI framework can create a bundle and run `jcv ingest DIRECTORY` without referencing Avalonia. Ingestion and Avalonia captures use identical baseline, review, and approval operations.

Comparison defaults to decoded RGBA equality, so PNG encoding metadata is irrelevant. Configure `policy.channelTolerance` (0–255) and `policy.maxChangedPixelRatio` (0–1) in `jcv.json`, or override per capture. Both boundaries are inclusive; a dimension change always fails. Exact matches with zero changed pixels omit storing a diff PNG (identical artifact hashes also skip decoding). When one or more pixels exceed tolerance, a difference image highlighting those pixels is stored even if the total is within an allowed ratio. Policies are recorded in results and shown during review. There is no automatic resizing, perceptual matching, retry-to-pass, or baseline update.

## Local MCP server

`jcv mcp --config /absolute/path/jcv.json --targets /absolute/path/jcv.mcp.json` exposes visual testing over stdio. Configure named test commands, then let an MCP client launch runs, poll or cancel execution, inspect results and PNG images, ingest bundles, and recompare candidates. Baseline approval stays in the CLI/browser. See [MCP setup and tool reference](docs/mcp.md) and [sample target configuration](jcv.mcp.example.json).

## Architecture and next phase

- `Jc.Visual.Core`: versioned DTOs, bundle writer/reader, comparison engine, baseline operations, asynchronous `IVisualStore` boundary, and HTTP DTOs.
- `Jc.Visual.Storage.FileSystem`: SHA-256 PNG artifacts, project catalogue, immutable run/revision files, and locked conditional channel updates.
- `Jc.Visual.Avalonia`: dispatcher-based headless control/window capture.
- `Jc.Visual.Cli`: process orchestration, store management, loopback review, and portable reports.

[Remote API contract](docs/remote-api.md) and [OpenAPI 3.1](docs/openapi.json) define the future service. `RemoteContractTests` exercises submission, server-owned comparison, idempotency, approval permissions, and revision conflicts over a real loopback HTTP connection using the same core/file store. It is deliberately a test fixture, not a deployable service. Production HTTP storage, authenticated hosting, durable run sessions/idempotency, object-store backends, and Git-provider checks remain phase two.

The local review API is an implementation detail, not the versioned remote API. It serves store-managed resources only, checks the loopback host, and requires a per-process session token for API requests and the exact same origin for mutations. It has no remote authentication or public-network mode.

Back up the store as a whole. There is no automatic deletion, garbage collection, or database migration in v1. Interrupted temporary files are ignored. Do not edit content-addressed artifacts or immutable manifests by hand. Future format changes must introduce a new schema version; readers reject unknown versions.

## Validation

`node --test tests/review.test.cjs` uses Node 22 without dependencies to check asynchronous catalogue/approval navigation.

`dotnet test Jc.Visual.sln` covers pixel/tolerance/alpha/dimension behaviour, baseline lifecycle and concurrency, project/channel/environment isolation, corruption, interrupted writes, bundle interoperability, failed-run restrictions, portable exports, HTTP protocol behaviour, and Avalonia theme/viewport/interaction captures. CI runs these tests on Linux, Windows, and macOS.
