using System.Diagnostics;
using System.Text.Json;
using Jc.Visual.Core;
using Jc.Visual.Storage.FileSystem;
using Jc.Visual.Cli;

return await Commands.ExecuteAsync(args);

namespace Jc.Visual.Cli
{
    public static class Commands
    {
        public static async Task<int> ExecuteAsync(string[] args)
        {
            try { return await ExecuteCore(args); }
            catch (RevisionConflictException ex) { Console.Error.WriteLine("Conflict: " + ex.Message); return 2; }
            catch (Exception ex) { Console.Error.WriteLine("Error: " + ex.Message); return 2; }
        }
        private static async Task<int> ExecuteCore(string[] args)
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { Console.WriteLine(Help); return 0; }
            var a = new CliArguments(args.Skip(1).ToArray());
            if (args[0] != "run" && a.Command.Length > 0) throw new InvalidDataException("Only run accepts a command after --.");
            var configPath = Path.GetFullPath(a.Option("config") ?? "jcv.json");
            if (args[0] == "init")
            {
                a.Validate("config", "project", "name", "store", "channel", "suite", "profile"); a.RequirePositionals(0);
                if (File.Exists(configPath)) throw new InvalidDataException("Configuration already exists; edit it explicitly.");
                var id = FileVisualStore.Id(a.Required("project"));
                var root = Path.GetFullPath(a.Option("store") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jc.Visual", "store"));
                var initial = new VisualConfig(1, id, a.Option("name") ?? id, root,
                    a.Option("channel") ?? "main", a.Option("suite") ?? "visual", a.Option("profile") ?? "default-v1", new());
                await new FileVisualStore(root).RegisterProjectAsync(new(id, initial.Name));
                Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
                await File.WriteAllTextAsync(configPath, VisualJson.Write(initial));
                Console.WriteLine($"Created {configPath}\nStore: {root}"); return 0;
            }
            VisualConfig? config = File.Exists(configPath) ? VisualJson.Read<VisualConfig>(await File.ReadAllTextAsync(configPath)) : null;
            if (config is not null) { VisualJson.Schema(config.SchemaVersion); config.Policy?.Validate(); }
            var storePath = a.Option("store") is { } explicitStore ? Path.GetFullPath(explicitStore) : config?.Store ?? throw new InvalidDataException("Use --store or create jcv.json with 'jcv init'.");
            if (!Path.IsPathRooted(storePath)) storePath = Path.GetFullPath(storePath, Path.GetDirectoryName(configPath)!);
            IVisualStore store = new FileVisualStore(storePath);
            var engine = new VisualEngine(store);
            string Project() => a.Option("project") ?? config?.ProjectId ?? throw new InvalidDataException("Specify --project.");
            string Channel() => a.Option("channel") ?? config?.Channel ?? "main";
            string Actor() => a.Option("actor") ?? Environment.UserName;
            switch (args[0])
            {
                case "projects":
                    a.Validate("config", "store"); a.RequirePositionals(0);
                    Console.WriteLine(VisualJson.Write(await store.ListProjectsAsync())); return 0;
                case "runs":
                    a.Validate("config", "store", "project"); a.RequirePositionals(0);
                    Console.WriteLine(VisualJson.Write(await store.ListRunsAsync(Project()))); return 0;
                case "run":
                case "ingest":
                {
                    a.Validate("config", "store", "project", "channel", "source-revision", "source-branch");
                    var project = Project();
                    if (!(await store.ListProjectsAsync()).Any(p => p.Id == project)) throw new InvalidDataException("Project is not registered. Run 'jcv init'.");
                    var start = await engine.BeginAsync(project, Channel(), a.Option("source-revision"), a.Option("source-branch"));
                    string bundle; int testExit = 0; string? error = null;
                    if (args[0] == "run")
                    {
                        a.RequirePositionals(0);
                        if (a.Command.Length == 0) throw new InvalidDataException("Usage: jcv run -- dotnet test <project>");
                        bundle = Path.GetFullPath(Path.Combine(".visual", "runs", start.Id, "bundle"));
                        Directory.CreateDirectory(bundle);
                        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(bundle)!, "start.json"), VisualJson.Write(start));
                        var psi = new ProcessStartInfo(a.Command[0]) { UseShellExecute = false };
                        foreach (var arg in a.Command.Skip(1)) psi.ArgumentList.Add(arg);
                        psi.Environment["JCV_BUNDLE"] = bundle;
                        psi.Environment["JCV_SUITE"] = config?.Suite ?? "visual";
                        psi.Environment["JCV_RENDER_PROFILE"] = config?.RenderProfile ?? "default-v1";
                        psi.Environment["JCV_POLICY"] = VisualJson.Write(config?.Policy ?? new());
                        Process? process = null;
                        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; try { process?.Kill(true); } catch (InvalidOperationException) { } };
                        Console.CancelKeyPress += cancel;
                        try
                        {
                            process = Process.Start(psi) ?? throw new IOException("Could not start test process.");
                            await process.WaitForExitAsync(); testExit = process.ExitCode;
                            if (testExit != 0) error = $"Test process exited with code {testExit}. Partial captures retained at {bundle}.";
                        }
                        catch (Exception ex) { testExit = -1; error = ex.Message; }
                        finally { Console.CancelKeyPress -= cancel; process?.Dispose(); }
                    }
                    else { a.RequirePositionals(1); bundle = Path.GetFullPath(a.Positionals[0]); }
                    var captured = await CaptureFiles.ReadAsync(bundle);
                    error = string.Join("\n", new[] { error, captured.Error }.Where(s => s is not null));
                    var run = await engine.CompleteAsync(start, captured.Snapshots,
                        (hash, ct) => CaptureFiles.ReadArtifactAsync(bundle, hash, ct), testExit, error.Length == 0 ? null : error);
                    PrintRun(run); return Exit(run);
                }
                case "recompare":
                {
                    a.Validate("config", "store", "project"); a.RequirePositionals(1);
                    var previous = await store.GetRunAsync(Project(), a.Positionals[0]);
                    var start = await engine.BeginAsync(Project(), previous.Channel, previous.SourceRevision, previous.SourceBranch);
                    var run = await engine.CompleteAsync(start, previous.Results.Select(r => r.Snapshot),
                        (hash, ct) => store.GetArtifactAsync(Project(), hash, ct), previous.TestExitCode, previous.Error);
                    PrintRun(run); return Exit(run);
                }
                case "approve":
                {
                    a.Validate("config", "store", "project", "snapshot", "actor", "reason"); a.RequirePositionals(1);
                    var run = await store.GetRunAsync(Project(), a.Positionals[0]);
                    var revision = await engine.ApproveAsync(Project(), new(run.Id, run.BaselineRevision,
                        a.Options("snapshot"), Actor(), a.Required("reason")));
                    Console.WriteLine($"Approved {revision.Id}"); return 0;
                }
                case "baseline":
                {
                    a.RequirePositionals(1);
                    if (a.Positionals[0] == "fork")
                    {
                        a.Validate("config", "store", "project", "from", "to", "actor", "reason");
                        Console.WriteLine(VisualJson.Write(await engine.ForkAsync(Project(), a.Required("from"), a.Required("to"), Actor(), a.Required("reason"))));
                    }
                    else if (a.Positionals[0] == "remove")
                    {
                        a.Validate("config", "store", "project", "channel", "expected-revision", "snapshot", "actor", "reason");
                        Console.WriteLine(VisualJson.Write(await engine.RemoveAsync(Project(), Channel(), a.Required("expected-revision"),
                            a.Options("snapshot"), Actor(), a.Required("reason"))));
                    }
                    else throw new InvalidDataException("Use 'baseline fork' or 'baseline remove'.");
                    return 0;
                }
                case "review":
                    a.Validate("config", "store", "project", "port", "no-open");
                    if (a.Positionals.Count > 1) throw new InvalidDataException("Specify at most one run ID.");
                    await ReviewServer.RunAsync(store, a.Option("port") is { } port ? int.Parse(port) : 0,
                        a.Option("project") ?? config?.ProjectId, a.Positionals.FirstOrDefault(), !a.Has("no-open")); return 0;
                case "report":
                    a.Validate("config", "store", "project", "output"); a.RequirePositionals(1);
                    await ReviewServer.ExportAsync(store, Project(), a.Positionals[0], a.Required("output")); return 0;
                default: throw new InvalidDataException($"Unknown command '{args[0]}'. Use jcv help.");
            }
        }
        private static int Exit(RunManifest run) => run.State == RunState.Error ? 2 : run.Passed ? 0 : 1;
        private static void PrintRun(RunManifest run)
        {
            Console.WriteLine($"Run {run.Id}  project={run.ProjectId}  channel={run.Channel}  baseline={run.BaselineRevision ?? "(empty)"}");
            foreach (var result in run.Results) Console.WriteLine($"{result.Status,-8} {result.Snapshot.Id} ({result.Snapshot.Variant.Theme}) key={result.Snapshot.Key} {result.Error}");
            if (run.Error is not null) Console.Error.WriteLine(run.Error);
            Console.WriteLine($"Review: jcv review {run.Id} --project {run.ProjectId}");
        }
        private const string Help = """
            Jc.Visual — central screenshot comparison and baseline review
            init --project ID [--name NAME] [--store PATH] [--channel main] [--suite visual] [--profile ID]
            run [--source-revision SHA] [--source-branch BRANCH] -- dotnet test PROJECT
            ingest BUNDLE_DIRECTORY
            projects | runs
            review [RUN_ID] [--port PORT] [--no-open]
            approve RUN_ID --snapshot KEY [--snapshot KEY…] --reason TEXT [--actor NAME]
            recompare RUN_ID
            baseline fork --from CHANNEL --to CHANNEL --reason TEXT
            baseline remove --expected-revision ID --snapshot KEY --reason TEXT [--channel CHANNEL]
            report RUN_ID --output DIRECTORY
            Common: --config PATH (default jcv.json), --store PATH, --project ID.
            Exit codes: 0 success, 1 visual differences/new snapshots, 2 execution/configuration/storage failure.
            """;
    }

    internal sealed class CliArguments
    {
        private readonly Dictionary<string, List<string>> options = [];
        public List<string> Positionals { get; } = [];
        public string[] Command { get; }
        public CliArguments(string[] args)
        {
            int separator = Array.IndexOf(args, "--");
            Command = separator < 0 ? [] : args[(separator + 1)..];
            for (int i = 0; i < (separator < 0 ? args.Length : separator); i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) { Positionals.Add(args[i]); continue; }
                var key = args[i][2..];
                string value;
                if (key == "no-open") value = "true";
                else if (++i < (separator < 0 ? args.Length : separator) && !args[i].StartsWith("--", StringComparison.Ordinal)) value = args[i];
                else throw new InvalidDataException($"Missing value for --{key}.");
                if (!options.TryGetValue(key, out var values)) options[key] = values = [];
                values.Add(value);
            }
        }
        public string? Option(string key) => options.TryGetValue(key, out var v) ? v.Count == 1 ? v[0] : throw new InvalidDataException($"--{key} may only appear once.") : null;
        public IReadOnlyList<string> Options(string key) => options.TryGetValue(key, out var v) ? v : [];
        public string Required(string key) => Option(key) ?? throw new InvalidDataException($"Specify --{key}.");
        public bool Has(string key) => options.ContainsKey(key);
        public void RequirePositionals(int count) { if (Positionals.Count != count) throw new InvalidDataException($"Expected {count} positional argument(s)."); }
        public void Validate(params string[] allowed)
        {
            var unknown = options.Keys.Except(allowed).FirstOrDefault();
            if (unknown is not null) throw new InvalidDataException($"Unknown option --{unknown}.");
        }
    }
}
