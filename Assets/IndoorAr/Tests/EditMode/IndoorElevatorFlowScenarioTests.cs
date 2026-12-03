using System.Collections.Generic;
using System.Linq;
using IndoorAr.Editor.FlowScenarios;
using NUnit.Framework;

/// <summary>Every flow scenario (Editor/FlowScenarios), run without rendering: same checkpoints as IndoorElevatorFlowCapture.</summary>
public class IndoorElevatorFlowScenarioTests
{
    static IEnumerable<string> ScenarioIds() => FlowRegistry.All().Select(s => s.Id);

    [TestCaseSource(nameof(ScenarioIds))]
    public void ScenarioCheckpointsPass(string id)
    {
        var results = FlowRegistry.Run(FlowRegistry.All().Single(s => s.Id == id));
        var failed = results.Where(r => !r.pass).Select(r => $"{r.checkpoint}\n  expected: {r.expected}\n  actual:   {r.actual}");
        Assert.IsNotEmpty(results, "no checkpoints");
        Assert.IsEmpty(failed, string.Join("\n", failed));
    }
}
