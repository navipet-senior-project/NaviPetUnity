using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S03 : FlowScenario
    {
        public override string Id => "S03";
        public override string Spec => "#109 tapping I'm on Floor 3 is a fresh fix against one off-floor plate";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
            yield return WalkLeg();
            yield return Ride(3);
            yield return Tap("I'm on Floor 3");
            yield return TurnToRoute();
            yield return Advance(IndoorFloorBarometer.SettleWindowS + 1f);
            foreach (var step in S02.OffFloorPlateChecks()) yield return step;
        }
    }
}
