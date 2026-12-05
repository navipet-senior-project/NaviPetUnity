using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S04 : FlowScenario
    {
        public override string Id => "S04";
        public override string Spec => "#110 Retry clears the failure card and immediately starts another localization attempt";

        public override IEnumerable<FlowStep> Steps()
        {
            var attempts = 0;
            yield return Start(new FlowStart
            {
                Door = "VEC119", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), DeferFirstFix = true,
            });
            yield return LocalizeFails();
            yield return Advance(IndoorArSession.LocalizeTimeoutS);
            yield return LocalizeFails();
            yield return Advance(IndoorArSession.LocalizeTimeoutS);
            yield return Check("failure-card", new Expect
            {
                State = IndoorArState.Localizing, Title = "Couldn't find your position",
                Buttons = new[] { "Try again", "Back to map" }, RouteFloor = 0, RouteLine = false,
            });
            yield return Do("remember attempt count", d => attempts = d.Localizer.AttemptCount);
            yield return Tap("Try again");
            yield return Check("retry-starts-new-attempt", new Expect
            {
                State = IndoorArState.Localizing, NotTitle = "Couldn't find your position",
                NoButtons = new[] { "Try again" }, RouteLine = false,
            }.And("new localization attempts", "1", d => (d.Localizer.AttemptCount - attempts).ToString()));
            yield return Plate("VEC120");
            yield return LocalizeOn(1);
            yield return Advance(LiveDoorHud.LocationFoundHoldS + .1f);
            yield return TurnToRoute();
            yield return Walk(1f);
            yield return Check("retry-success-route", new Expect
            {
                State = IndoorArState.Pinned, RouteFloor = 1, EndPin = "door", RouteLine = true,
                NoButtons = new[] { "Try again" },
            });
        }
    }
}
