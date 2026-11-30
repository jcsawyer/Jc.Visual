using System.Text.Json;
using Jc.Visual.Core;
using Xunit;

namespace Jc.Visual.Tests;

public sealed class ContractSchemaTests
{
    [Fact] public void Published_schema_properties_match_serialized_public_dtos()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "openapi.json")));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var snapshot = VisualTests.Entry(VisualTests.Png());
        var start = new RunStart("run", "app", "main", null, DateTimeOffset.UtcNow);
        var result = new ComparisonResult(snapshot, VisualStatus.New);
        var run = new RunManifest(1, "run", "app", "main", null, start.StartedAt, null, null, RunState.Complete, 0, [result]);
        var revision = new BaselineRevision(1, "revision", null, "actor", "reason", start.StartedAt, run.Id,
            new Dictionary<string, Snapshot> { [snapshot.Key] = snapshot });
        var examples = new Dictionary<string, object>
        {
            ["Project"] = new Project("app", "App"), ["Snapshot"] = snapshot,
            ["ComparisonPolicy"] = snapshot.Policy, ["RenderEnvironment"] = snapshot.Environment,
            ["SnapshotVariant"] = snapshot.Variant, ["PixelBounds"] = new PixelBounds(0, 0, 1, 1),
            ["CaptureBundle"] = new CaptureBundle(1, [snapshot]), ["ComparisonResult"] = result,
            ["RunStart"] = start, ["RunManifest"] = run, ["BaselineRevision"] = revision,
            ["CreateRunRequest"] = new CreateRunRequest(1, "main"),
            ["CompleteRunRequest"] = new CompleteRunRequest(1, [snapshot]),
            ["ApprovalRequest"] = new ApprovalRequest(run.Id, null, [snapshot.Key], "actor", "reason"),
            ["ForkChannelRequest"] = new ForkChannelRequest("main", "feature", "actor", "reason"),
            ["RemoveBaselinesRequest"] = new RemoveBaselinesRequest("main", "revision", [snapshot.Key], "actor", "reason"),
            ["ApiError"] = new ApiError("invalid_request", "Example"),
            ["ProjectPage"] = new Page<Project>([new("app", "App")], null), ["RunPage"] = new Page<RunManifest>([run], null)
        };
        foreach (var (name, example) in examples)
        {
            var encoded = JsonSerializer.SerializeToElement(example, example.GetType(), VisualJson.Options);
            var actual = encoded.EnumerateObject().Select(p => p.Name).Order().ToArray();
            var published = schemas.GetProperty(name).GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToArray();
            Assert.Equal(published, actual);
        }
        CheckReferences(document.RootElement, schemas);
        Assert.Equal("3.1.0", document.RootElement.GetProperty("openapi").GetString());
    }
    private static void CheckReferences(JsonElement element, JsonElement schemas)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
                if (property.Name == "$ref") Assert.True(schemas.TryGetProperty(property.Value.GetString()!.Split('/')[^1], out _));
                else CheckReferences(property.Value, schemas);
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CheckReferences(item, schemas);
    }
}
