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
                case "mcp":
                    a.Validate("config", "store", "project", "targets"); a.RequirePositionals(0);
                    if (config is null) throw new InvalidDataException("MCP requires an existing jcv.json configuration.");
                    await McpHost.RunAsync(store, config with { ProjectId = Project() },
                        Path.GetFullPath(a.Option("targets") ?? "jcv.mcp.json", Path.GetDirectoryName(configPath)!));
                    return 0;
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
                    if (args[0] == "run")
                    {
                        a.RequirePositionals(0);
                        if (a.Command.Length == 0) throw new InvalidDataException("Usage: jcv run -- dotnet test <project>");
                    }
                    else a.RequirePositionals(1);
                    var service = new RunService(store);
                    var start = await service.BeginAsync(Project(), Channel(), a.Option("source-revision"), a.Option("source-branch"));
                    RunManifest run;
                    if (args[0] == "run")
                    {
                        using var cancellation = new CancellationTokenSource();
                        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
                        Console.CancelKeyPress += cancel;
                        try { run = await service.ExecuteAsync(start, config, a.Command[0], a.Command.Skip(1).ToArray(), Environment.CurrentDirectory, ct: cancellation.Token); }
                        finally { Console.CancelKeyPress -= cancel; }
                    }
                    else run = await service.IngestAsync(start, Path.GetFullPath(a.Positionals[0]));
                    PrintRun(run); return Exit(run);
                }
                case "recompare":
                {
                    a.Validate("config", "store", "project"); a.RequirePositionals(1);
                    var run = await new RunService(store).RecompareAsync(Project(), a.Positionals[0]);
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
            mcp [--targets PATH]  (stdio visual test tools)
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
