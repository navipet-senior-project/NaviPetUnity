using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>Regression: a same-floor walk and a stairs walk 1->3 still reach the door end to end.</summary>
    public sealed class S17 : FlowScenario
    {
        public override string Id => "S17";
        public override string Spec => "regression: same-floor route and stairs route 1->3 (1->2 has no stairs path in the map) still work end to end (walk to arrival)";

        public override IEnumerable<FlowStep> Steps()
        {
            // Same floor: floor-1 lobby to VEC119.
            yield return Start(new FlowStart { Door = "VEC119", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f) });
            yield return Check("same-floor-route", new Expect
            {
                Connector = "none", RouteFloor = 1, EndPin = "door", RouteLine = true, Buttons = new[] { "I'm here" },
                NoButtons = new[] { "Use stairs", "Use elevator" },
            });
            yield return WalkLeg();
            yield return Check("same-floor-at-door", new Expect { RouteFloor = 1, EndPin = "door", State = IndoorArState.Pinned });
            yield return Tap("I'm here");
            yield return Check("same-floor-arrival-card", new Expect { State = IndoorArState.Arrived, Buttons = new[] { "Done" } });
            yield return Tap("Done");
            yield return Check("same-floor-arrived", new Expect { Result = "\"status\":\"arrived\"" });

            // Stairs: beside the floor-1 stairwell to VEC201 on floor 2.
            // Spec says stairs 1->2, but floor 2's scanned hallway reaches neither stair landing (see
            // IndoorArRunnerTests.UnavailableConnectorKeepsCurrentRouteAndExplainsWhy), so 1->3 is the stairs walk the map has.
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECstairsF1A" });
            yield return Walk(1f);
            yield return Check("stairs-approach", new Expect { Connector = "stairs", RouteFloor = 1, RouteLine = true });
            yield return WalkLeg();
            yield return Check("stairs-top", new Expect { Connector = "stairs" });
            yield return WalkToDoor();
            yield return Check("stairs-exit-at-door", new Expect { RouteFloor = 3, EndPin = "door", State = IndoorArState.Pinned });
            yield return Tap("I'm here");
            yield return Check("stairs-arrival-card", new Expect { State = IndoorArState.Arrived, Buttons = new[] { "Done" } });
            yield return Tap("Done");
            yield return Check("stairs-arrived", new Expect { Result = "\"status\":\"arrived\"" });
        }
    }
}
