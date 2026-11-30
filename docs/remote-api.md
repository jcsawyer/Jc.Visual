# Remote visual testing API

Status: **specified for phase two**, with DTOs in `RemoteContracts.cs` and an executable test-only HTTP fixture. The shipped browser server is loopback-only and does not implement this production protocol.

[openapi.json](openapi.json) is the versioned OpenAPI 3.1 contract. JSON uses camelCase properties and enum strings, explicit schema version 1 for run/capture manifests, and UTC ISO-8601 timestamps. Unknown schema versions must be rejected; additive optional fields within v1 may be ignored. Project/run/revision IDs are safe ASCII identifiers. Channel names may contain slashes and must be URL-escaped as a single segment; the service must decode that segment once before looking it up.

Illustrative request/response JSON is in [examples/](examples/README.md).

## Submission flow

1. Register a stable project with `POST /api/v1/projects`. Repeating identical registration is idempotent; conflicting registration returns 409.
2. `POST /projects/{projectId}/runs` with `CreateRunRequest` and `Idempotency-Key` returns `RunStart`: run ID and immutable pinned baseline revision (null for a new channel). Persist source commit/branch as metadata, not identity.
3. Capture screenshots. Upload each PNG to `PUT /projects/{projectId}/artifacts/{sha256}`. Verify PNG content, dimensions, size and hash; identical uploads are idempotent. The service must stream into a bounded temporary file, validate, then publish atomically. Limits: 64 MiB per PNG, 16 million pixels, 4 MiB per JSON body.
4. `POST /projects/{projectId}/runs/{runId}/complete` with `CompleteRunRequest` submits snapshot metadata and the test exit code. The service resolves every artifact and baseline, runs the shared engine itself, and returns `RunManifest`. Never trust client-computed metrics or approval outcomes. Missing/corrupt artifacts create error results; execution errors produce an unapprovable error run.
5. Retrieve results and referenced images for review. `POST /projects/{projectId}/approvals` submits selected returned keys, the run's expected baseline revision, actor, and reason. The authenticated identity takes precedence over the request's display actor. Stale updates return 409 without moving the channel.

Create-run idempotency keys are scoped to project and authenticated submitter. Persist the canonical body and response for the lifetime of the run; retries with an identical body return the original run, and a different body returns 409. Completion is similarly idempotent by run ID plus canonical request body. Serialize concurrent completion attempts. Approvals use optimistic concurrency: a retry after a successful but disconnected response may return 409; fetch current revision/history and resolve the outcome before another approval.

A remote client must retain bundles locally until submission succeeds. Do not silently fall back to approving a local baseline during network failure. Future offline synchronization must preserve remote revision checks.

## Review and baseline operations

List projects/runs with `limit` (default 50, maximum 100) and opaque `cursor`. Return `Page<T>` with `items` and `nextCursor`. Project ordering is by stable ID; runs order newest first with run ID as a tie-breaker. Cursors must retain their ordering boundary so concurrent inserts do not duplicate entries.

Read current channel revisions and immutable revisions separately. Return 404 for an absent channel; creation of a run against that channel still pins an empty baseline. There is no implicit fallback channel. Forking a channel copies its current entries into a new channel; an existing target is a conflict. Explicit baseline removals require the expected channel revision and selected existing keys. Filtered runs never imply removal.

Store PNGs by hash within a project; authorization must be enforced even if a hash is known. Deduplication across projects is an internal optimization and must not expose existence or contents to other projects.

## Errors and permissions

Use `ApiError { code, message, requestId }`: 400 invalid input/unsupported schema, 401 unauthenticated, 403 insufficient project permission, 404 missing resource, 409 revision/idempotency conflict, 413 upload/body limit. Keep operational details and filesystem paths out of remote error responses.

All production endpoints require HTTPS and bearer authentication. Permissions are project-scoped `read`, `submit`, and `approve`. Submitters may capture/upload/finalise; approval, channel creation and retirement require approver access. Never hand approval credentials to untrusted pull-request jobs. The future host is responsible for authenticating identities, enforcing these permissions, and durable audit/idempotency records.

## Service and provider boundary

`IVisualStore` is the backing persistence contract used by `VisualEngine`: projects, immutable artifacts/runs/revisions, and compare-and-swap channel updates. A future object-store/database implementation must preserve those guarantees. The public HTTP API exposes higher-level capture and approval operations so comparisons remain authoritative on the service. Its future client/remote provider should orchestrate this protocol rather than remotely writing arbitrary `RunManifest` results through the backing-store interface.

The executable fixture tests this distinction: it sends screenshots/metadata over HTTP, compares on the server, checks submit-versus-approve credentials and stale revisions, then verifies equivalence with direct engine/file-store results. It holds run sessions and idempotency records in memory for tests only; it is not production host code.
