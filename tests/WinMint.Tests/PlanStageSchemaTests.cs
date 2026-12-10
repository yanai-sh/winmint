using System.Text.Json;

using WinMint.Orchestrator;

namespace WinMint.Tests;

public sealed class PlanStageSchemaTests
{
    [Fact]
    public void Plan_dump_and_materialized_stages_have_distinct_schema_ids()
    {
        Assert.Equal(
            "winmint.plan.stages/v1",
            Schema(BuildPlan.SerializePlanStagesFile([])));
        Assert.Equal(
            "winmint.servicing.stages/v1",
            Schema(ImageServicing.SerializeServicingStagesFile(
                [])));
    }

    private static string Schema(string json)
    {
        using JsonDocument parsed = JsonDocument.Parse(json);
        return parsed.RootElement.GetProperty("schemaVersion").GetString()!;
    }
}
