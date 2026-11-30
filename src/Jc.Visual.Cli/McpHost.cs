using Jc.Visual.Core;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Server;

namespace Jc.Visual.Cli;

public sealed record McpTarget(string Name, string Executable, string[] Arguments,
    string WorkingDirectory = ".", string? Description = null, int TimeoutSeconds = 600);
public sealed record McpTargetConfig(int SchemaVersion, McpTarget[] Targets);
public sealed record McpContext(IVisualStore Store, VisualConfig Config, string Workspace, McpTarget[] Targets)
{
    public static async Task<McpContext> LoadAsync(IVisualStore store, VisualConfig config, string path)
    {
        if (!(await store.ListProjectsAsync()).Any(p => p.Id == config.ProjectId))
            throw new InvalidDataException("Project is not registered. Run 'jcv init'.");
        var settings = VisualJson.Read<McpTargetConfig>(await File.ReadAllTextAsync(path));
        VisualJson.Schema(settings.SchemaVersion);
        if (settings.Targets is null) throw new InvalidDataException("Targets must be an array (it may be empty).");
        var root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in settings.Targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.Name) || !names.Add(target.Name) ||
                string.IsNullOrWhiteSpace(target.Executable) || target.Arguments is null ||
                target.Arguments.Any(a => a is null) || target.TimeoutSeconds is < 1 or > 86400 ||
                string.IsNullOrWhiteSpace(target.WorkingDirectory))
                throw new InvalidDataException("Targets require distinct names, an executable, arguments, a working directory, and a timeout of 1–86400 seconds.");
        }
        return new(store, config, root, settings.Targets.Select(t => t with
        {
            WorkingDirectory = Path.GetFullPath(t.WorkingDirectory, root),
            Executable = t.Executable.Contains('/') || t.Executable.Contains('\\')
                ? Path.GetFullPath(t.Executable, root) : t.Executable
        }).ToArray());
    }

    /// <summary>Reject links throughout imported bundles, including their artifacts.</summary>
    public string BundlePath(string path)
    {
        var full = Path.GetFullPath(path, Workspace);
        var relative = Path.GetRelativePath(Workspace, full);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
            throw new InvalidDataException("Bundle must be within the configured workspace.");
        var current = Workspace;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            RejectLink(current);
        }
        if (!Directory.Exists(full)) throw new InvalidDataException("Bundle directory does not exist.");
        CheckDirectory(full);
        return full;
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Bundle paths must not contain symbolic links or reparse points.");
    }
    private static void CheckDirectory(string path)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            RejectLink(entry);
            if (Directory.Exists(entry)) CheckDirectory(entry);
        }
    }
}

public static class McpHost
{
    public static async Task RunAsync(IVisualStore store, VisualConfig config, string targetsPath)
    {
        var context = await McpContext.LoadAsync(store, config, targetsPath);
        await using var operations = new McpOperations(context);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], DisableDefaults = true });
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Services.AddSingleton(context);
        builder.Services.AddSingleton(operations);
        builder.Services.AddMcpServer().WithStdioServerTransport().WithTools<McpTools>(serializerOptions: VisualJson.Options);
        await builder.Build().RunAsync();
    }
}
