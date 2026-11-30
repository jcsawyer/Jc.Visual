using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Jc.Visual.Core;
using Jc.Visual.Storage.FileSystem;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jc.Visual.Tests;

/// <summary>Executable HTTP protocol fixture, not a production service. Comparisons run on
/// the server and use the same store/engine as the local workflow.</summary>
public sealed class RemoteContractTests
{
    [Fact]
    public async Task Http_submission_approval_conflicts_and_file_store_have_equivalent_results()
    {
        var root = Path.Combine(Path.GetTempPath(), "jcv-http-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileVisualStore(root);
            await using var server = await ContractServer.Start(store);
            using var client = server.Client;
            var project = await client.PostAsJsonAsync("projects", new Project("app", "Remote App"), VisualJson.Options);
            project.EnsureSuccessStatusCode();
            var listing = await client.GetFromJsonAsync<Page<Project>>("projects?limit=1", VisualJson.Options);
            Assert.Equal("app", Assert.Single(listing!.Items).Id);
            var png = VisualTests.Png(); var snapshot = VisualTests.Entry(png);
            var bytes = new ByteArrayContent(png); bytes.Headers.ContentType = new("image/png");
            (await client.PutAsync($"projects/app/artifacts/{snapshot.Artifact}", bytes)).EnsureSuccessStatusCode();
            var request = new CreateRunRequest(1, "main", "abc123", "feature");
            var first = await Create(client, request, "first");
            Assert.Equal(first.Id, (await Create(client, request, "first")).Id);
            var stale = await Create(client, request, "stale");
            var complete = new CompleteRunRequest(1, [snapshot]);
            var run = await Complete(client, first.Id, complete);
            Assert.Equal(VisualStatus.New, Assert.Single(run.Results).Status);
            Assert.Equal(run.Id, (await Complete(client, first.Id, complete)).Id);
            await Complete(client, stale.Id, complete);
            // Submit credentials can upload and complete, but cannot approve.
            var approval = new ApprovalRequest(first.Id, null, [snapshot.Key], "reviewer", "Initial baseline");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("projects/app/approvals", approval, VisualJson.Options)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new("Bearer", "approver-test-token");
            var response = await client.PostAsJsonAsync("projects/app/approvals", approval, VisualJson.Options);
            response.EnsureSuccessStatusCode();
            var revision = (await response.Content.ReadFromJsonAsync<BaselineRevision>(VisualJson.Options))!;
            Assert.Equal(revision.Id, (await store.GetBaselineAsync("app", "main"))!.Id);
            var conflict = await client.PostAsJsonAsync("projects/app/approvals", approval with { RunId = stale.Id }, VisualJson.Options);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal("revision_conflict", (await conflict.Content.ReadFromJsonAsync<ApiError>(VisualJson.Options))!.Code);
            var verified = await Complete(client, (await Create(client, request, "verified")).Id, complete);
            Assert.True(verified.Passed);
            var fetched = await client.GetByteArrayAsync($"projects/app/artifacts/{snapshot.Artifact}"); Assert.Equal(png, fetched);
            var local = await new VisualEngine(store).CompleteAsync(await new VisualEngine(store).BeginAsync("app", "main"),
                [snapshot], (_, _) => Task.FromResult(png));
            Assert.Equal(local.Results[0], verified.Results[0]);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"projects/app/artifacts/{new string('0', 64)}", new ByteArrayContent(png))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("projects/app/runs", new CreateRunRequest(2, "main"), VisualJson.Options)).StatusCode);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    private static async Task<RunStart> Create(HttpClient client, CreateRunRequest body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "projects/app/runs") { Content = JsonContent.Create(body, options: VisualJson.Options) };
        request.Headers.Add("Idempotency-Key", key);
        using var response = await client.SendAsync(request); response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RunStart>(VisualJson.Options))!;
    }
    private static async Task<RunManifest> Complete(HttpClient client, string run, CompleteRunRequest body)
    {
        using var response = await client.PostAsJsonAsync($"projects/app/runs/{run}/complete", body, VisualJson.Options);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RunManifest>(VisualJson.Options))!;
    }

    private sealed class ContractServer(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client => client;
        public async ValueTask DisposeAsync() { client.Dispose(); await app.StopAsync(); await app.DisposeAsync(); }
        public static async Task<ContractServer> Start(IVisualStore store)
        {
            var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build(); var engine = new VisualEngine(store);
            var starts = new ConcurrentDictionary<string, RunStart>();
            var keys = new ConcurrentDictionary<string, (string Body, RunStart Start)>();
            var completions = new ConcurrentDictionary<string, (string Body, RunManifest Run)>();
            app.Use(async (context, next) =>
            {
                var auth = context.Request.Headers.Authorization.ToString();
                if (auth is not ("Bearer submit-test-token" or "Bearer approver-test-token")) { context.Response.StatusCode = 401; return; }
                if (context.Request.Path.Value!.EndsWith("/approvals", StringComparison.Ordinal) && auth != "Bearer approver-test-token") { context.Response.StatusCode = 403; return; }
                try { await next(context); }
                catch (Exception ex)
                {
                    context.Response.StatusCode = ex is RevisionConflictException ? 409 : 400;
                    await context.Response.WriteAsJsonAsync(new ApiError(ex is RevisionConflictException ? "revision_conflict" : "invalid_request", ex.Message), VisualJson.Options);
                }
            });
            var api = app.MapGroup("/api/v1");
            api.MapPost("/projects", async (Project project) => { await store.RegisterProjectAsync(project); return Results.Json(project, VisualJson.Options, statusCode: 201); });
            api.MapGet("/projects", async () => Results.Json(new Page<Project>(await store.ListProjectsAsync(), null), VisualJson.Options));
            api.MapPut("/projects/{project}/artifacts/{hash}", async (string project, string hash, HttpRequest request) =>
            {
                using var output = new MemoryStream(); await request.Body.CopyToAsync(output);
                if (Snapshot.Hash(output.ToArray()) != hash) throw new InvalidDataException("Artifact hash mismatch.");
                await store.PutArtifactAsync(project, output.ToArray()); return Results.NoContent();
            });
            api.MapGet("/projects/{project}/artifacts/{hash}", async (string project, string hash) => Results.Bytes(await store.GetArtifactAsync(project, hash), "image/png"));
            api.MapPost("/projects/{project}/runs", async (string project, CreateRunRequest body, HttpRequest request) =>
            {
                VisualJson.Schema(body.SchemaVersion);
                var key = project + "/" + request.Headers["Idempotency-Key"].ToString();
                if (key.EndsWith('/')) throw new InvalidDataException("Idempotency-Key required.");
                var json = VisualJson.Write(body);
                if (keys.TryGetValue(key, out var existing))
                {
                    if (existing.Body != json) throw new RevisionConflictException("Idempotency key reused with different input.");
                    return Results.Json(existing.Start, VisualJson.Options);
                }
                var start = await engine.BeginAsync(project, body.Channel, body.SourceRevision, body.SourceBranch);
                starts[start.Id] = start; keys[key] = (json, start);
                return Results.Json(start, VisualJson.Options, statusCode: 201);
            });
            api.MapPost("/projects/{project}/runs/{id}/complete", async (string project, string id, CompleteRunRequest body) =>
            {
                VisualJson.Schema(body.SchemaVersion); var json = VisualJson.Write(body);
                if (completions.TryGetValue(id, out var existing))
                {
                    if (json != existing.Body) throw new RevisionConflictException("Completion input changed.");
                    return Results.Json(existing.Run, VisualJson.Options);
                }
                var start = starts[id]; if (start.ProjectId != project) throw new InvalidDataException("Wrong project.");
                var run = await engine.CompleteAsync(start, body.Snapshots, (hash, ct) => store.GetArtifactAsync(project, hash, ct), body.TestExitCode, body.ExecutionError);
                completions[id] = (json, run); return Results.Json(run, VisualJson.Options);
            });
            api.MapPost("/projects/{project}/approvals", async (string project, ApprovalRequest request) => Results.Json(await engine.ApproveAsync(project, request), VisualJson.Options));
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            var client = new HttpClient { BaseAddress = new Uri(address + "/api/v1/") };
            client.DefaultRequestHeaders.Authorization = new("Bearer", "submit-test-token");
            return new(app, client);
        }
    }
}
