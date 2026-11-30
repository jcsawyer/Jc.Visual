using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Jc.Visual.Core;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Jc.Visual.Cli;

public static class ReviewServer
{
    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Jc.Visual.Cli.Web." + name)
            ?? throw new InvalidOperationException("Missing embedded review resource: " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    public static async Task RunAsync(IVisualStore store, int port = 0, string? project = null, string? run = null, bool open = true)
    {
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase));
        });
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 1024 * 1024);
        await using var app = builder.Build();
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' blob: data:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            // Protect against DNS rebinding as well as cross-origin requests.
            if (context.Request.Host.Host != "127.0.0.1") { context.Response.StatusCode = 403; return; }
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                var supplied = context.Request.Headers["X-Jcv-Token"].ToString();
                if (supplied.Length != token.Length || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(token)))
                { context.Response.StatusCode = 403; return; }
                if (!HttpMethods.IsGet(context.Request.Method) &&
                    context.Request.Headers.Origin.ToString() != $"http://{context.Request.Host}")
                { context.Response.StatusCode = 403; return; }
            }
            try { await next(context); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Response.StatusCode = ex is RevisionConflictException ? 409 : ex is FileNotFoundException or DirectoryNotFoundException ? 404 : 400;
                await context.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
        });
        app.MapGet("/", () => Results.Content(Resource("index.html").Replace("__BOOTSTRAP__",
            VisualJson.Write(new { token, project, run, actor = Environment.UserName, offline = false })), "text/html"));
        app.MapGet("/review.js", () => Results.Content(Resource("review.js"), "text/javascript"));
        app.MapGet("/review.css", () => Results.Content(Resource("review.css"), "text/css"));
        app.MapGet("/api/projects", async () => await store.ListProjectsAsync());
        app.MapGet("/api/projects/{projectId}/runs", async (string projectId) => await store.ListRunsAsync(projectId));
        app.MapGet("/api/projects/{projectId}/runs/{runId}", async (string projectId, string runId) => await store.GetRunAsync(projectId, runId));
        app.MapGet("/api/projects/{projectId}/baseline", async (string projectId, string channel) => Results.Text(VisualJson.Write(await store.GetBaselineAsync(projectId, channel)), "application/json"));
        app.MapGet("/api/projects/{projectId}/revisions/{revisionId}", async (string projectId, string revisionId) => Results.Text(VisualJson.Write(await store.GetRevisionAsync(projectId, revisionId)), "application/json"));
        app.MapGet("/api/projects/{projectId}/artifacts/{hash}", async (string projectId, string hash) => Results.Bytes(await store.GetArtifactAsync(projectId, hash), "image/png"));
        app.MapPost("/api/projects/{projectId}/approvals", async (string projectId, ApprovalRequest request) =>
            await new VisualEngine(store).ApproveAsync(projectId, request));
        Console.WriteLine("Local review server: Ctrl+C to stop. Filesystem actor names are informational.");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Console.WriteLine(address);
        if (open)
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
            catch (Exception ex) { Console.Error.WriteLine($"Open {address} in your browser ({ex.Message})."); }
        }
        await app.WaitForShutdownAsync();
    }
    public static async Task ExportAsync(IVisualStore store, string project, string runId, string directory)
    {
        var run = await store.GetRunAsync(project, runId);
        var projects = (await store.ListProjectsAsync()).Where(p => p.Id == project).ToArray();
        var baseline = await store.GetBaselineAsync(project, run.Channel);
        var images = new Dictionary<string, string>();
        foreach (var hash in run.Results.SelectMany(r => new[] { r.Snapshot.Artifact, r.BaselineArtifact, r.DiffArtifact }).OfType<string>().Distinct())
        {
            try { images[hash] = "data:image/png;base64," + Convert.ToBase64String(await store.GetArtifactAsync(project, hash)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { Console.Error.WriteLine($"Artifact {hash}: {ex.Message}"); }
        }
        var history = new List<BaselineRevision>();
        for (var revision = baseline; revision is not null; revision = revision.Parent is null ? null : await store.GetRevisionAsync(project, revision.Parent)) history.Add(revision);
        Directory.CreateDirectory(directory);
        var data = new { offline = true, project, run = runId, actor = "", projects, runs = new[] { run }, baseline, history, images };
        await File.WriteAllTextAsync(Path.Combine(directory, "index.html"), Resource("index.html").Replace("__BOOTSTRAP__", VisualJson.Write(data)));
        await File.WriteAllTextAsync(Path.Combine(directory, "review.js"), Resource("review.js"));
        await File.WriteAllTextAsync(Path.Combine(directory, "review.css"), Resource("review.css"));
        Console.WriteLine(Path.GetFullPath(Path.Combine(directory, "index.html")));
    }
}
