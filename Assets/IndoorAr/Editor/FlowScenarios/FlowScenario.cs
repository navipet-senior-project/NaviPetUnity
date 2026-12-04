using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>
    /// One verification scenario from VERIFY.md. Add a scenario by dropping a new file with a
    /// <c>sealed class Sxx : FlowScenario</c> in this folder; <see cref="FlowRegistry.All"/> finds it.
    /// </summary>
    public abstract class FlowScenario
    {
        /// <summary>Matrix id, e.g. "S09".</summary>
        public abstract string Id { get; }
        /// <summary>Spec ref and one-line intent, e.g. "#113 up ride 1->3, tap".</summary>
        public abstract string Spec { get; }
        internal virtual bool CaptureTrimmedRibbon => false;
        /// <summary>The steps in order. Each <see cref="Check"/> is one checkpoint (assert + capture).</summary>
        public abstract IEnumerable<FlowStep> Steps();

        /// <summary>Fresh launch, facing the route after the first fix unless that fix is deferred.</summary>
        protected static FlowStep Start(FlowStart start) => Step($"start {start}", d => d.Begin(start));
        /// <summary>Walk this far along the route shown, following it into the next leg.</summary>
        protected static FlowStep Walk(float metres) => Step($"walk {metres} m", d => d.Walk(metres, untilLegEnds: false));
        /// <summary>Walk on through every leg (stairs, exit...) until the last route ends.</summary>
        protected static FlowStep WalkToDoor() => Step("walk to door", d => d.Walk(float.PositiveInfinity, untilLegEnds: false));
        /// <summary>Walk to the end of the leg shown now (stops early if the route changes or disappears).</summary>
        protected static FlowStep WalkLeg() => Step("walk leg", d => d.Walk(float.PositiveInfinity, untilLegEnds: true));
        /// <summary>Doors close, then the barometer ramps to floor <paramref name="toFloor"/>. The car is still moving: no settle.</summary>
        protected static FlowStep Ride(int toFloor) => Step($"ride to {toFloor}", d => d.Ride(toFloor));
        /// <summary>The user turns on the spot to face along the route shown (e.g. after stepping out of the car).</summary>
        protected static FlowStep TurnToRoute() => Step("turn to route", d => { d.FaceRoute(); d.Update(); });
        protected static FlowStep TrackingLost() => Step("tracking lost", d => d.SetTracking(false));
        protected static FlowStep TrackingRegained() => Step("tracking regained", d => d.SetTracking(true));
        /// <summary>The pending localization answers with a pose that puts the camera on <paramref name="floor"/>.</summary>
        protected static FlowStep LocalizeOn(int floor) => Step($"pose on floor {floor}", d => d.LocalizeOn(floor));
        protected static FlowStep LocalizeFails() => Step("localization fails", d => d.LocalizeFails());
        protected static FlowStep Offline() => Step("offline", d => d.SetOnline(false));
        protected static FlowStep Online() => Step("online", d => d.SetOnline(true));
        /// <summary>A sign plate read (twice, as OCR confirms), e.g. "VEC201" for a floor-2 plate.</summary>
        protected static FlowStep Plate(string text) => Step($"plate {text}", d => d.Plate(text));
        /// <summary>Tap the visible HUD button with exactly this label; fails if none is visible.</summary>
        protected static FlowStep Tap(string label) => Step($"tap \"{label}\"", d => d.Tap(label));
        /// <summary>Time passes (session timers, held pressure samples, HUD notice timers).</summary>
        protected static FlowStep Advance(float seconds) => Step($"advance {seconds} s", d => d.Advance(seconds));
        /// <summary>Checkpoint: asserts on the composed HUD view and route, then captures a PNG.</summary>
        protected static FlowStep Check(string name, Expect expect) => new() { Name = name, Expect = expect };
        /// <summary>Escape hatch for a seam the factories do not cover.</summary>
        protected static FlowStep Do(string name, Action<FlowDriver> action) => Step(name, action);

        static FlowStep Step(string name, Action<FlowDriver> run) => new() { Name = name, Run = run };
    }

    public sealed class FlowStep
    {
        public string Name;
        public Action<FlowDriver> Run;
        /// <summary>Set on checkpoints only.</summary>
        public Expect Expect;
    }

    /// <summary>Launch setup: the door to route to and where the user stands when the session pins.</summary>
    public sealed class FlowStart
    {
        /// <summary>Directory door key, e.g. "VEC330". Its first digit is the floor.</summary>
        public string Door;
        /// <summary>Directory marker the user starts beside, e.g. "VECelev1".</summary>
        public string Near;
        /// <summary>Map-space offset from <see cref="Near"/> before snapping onto the walk grid.</summary>
        public Vector3 Offset;
        public bool StepFree;
        public bool DeferFirstFix;
        /// <summary>Floor of <see cref="Near"/>; parsed from the marker id when 0.</summary>
        public int Floor;

        public override string ToString() => $"{Near}->{Door}{(StepFree ? " stepFree" : "")}";
    }

    /// <summary>What a checkpoint expects. Null fields are not checked.</summary>
    public sealed class Expect
    {
        /// <summary>HUD title; '*' matches any text.</summary>
        public string Title;
        /// <summary>HUD title must not match this; '*' matches any text.</summary>
        public string NotTitle;
        /// <summary>HUD detail; '*' matches any text.</summary>
        public string Detail;
        /// <summary>Button labels that must be visible.</summary>
        public string[] Buttons;
        /// <summary>Button labels that must not be visible.</summary>
        public string[] NoButtons;
        /// <summary>Floor ribbon drawn in the AR view.</summary>
        public bool? RouteLine;
        /// <summary>Floor the shown route is on; 0 means no route.</summary>
        public int? RouteFloor;
        /// <summary>"elevator", "stairs" or "none" (same-floor walk).</summary>
        public string Connector;
        /// <summary>Where the shown route starts: "door", a directory marker id, or "none".</summary>
        public string RouteStart;
        /// <summary>Where the shown route ends: "door", a directory marker id, or "none".</summary>
        public string EndPin;
        public IndoorArState? State;
        /// <summary>Text the delivered result JSON must contain.</summary>
        public string Result;
        /// <summary>A log line (substring) seen since the scenario started.</summary>
        public string Log;
        /// <summary>Extra checks: (what, expected, actual).</summary>
        public readonly List<(string What, string Expected, Func<FlowDriver, string> Actual)> Also = new();

        public Expect And(string what, string expected, Func<FlowDriver, string> actual)
        {
            Also.Add((what, expected, actual));
            return this;
        }

        internal List<(string What, string Expected, string Actual, bool Pass)> Evaluate(FlowDriver d)
        {
            var rows = new List<(string, string, string, bool)>();
            void Row(string what, string expected, string actual, bool pass) => rows.Add((what, expected, actual, pass));
            void Same(string what, object expected, object actual)
            {
                if (expected == null) return;
                Row(what, $"{expected}", $"{actual}", Equals($"{expected}", $"{actual}"));
            }

            var view = d.View;
            if (Title != null) Row("title", Title, view?.Title, Like(view?.Title, Title));
            if (NotTitle != null) Row("not title", NotTitle, view?.Title, !Like(view?.Title, NotTitle));
            if (Detail != null) Row("detail", Detail, view?.Detail, Like(view?.Detail, Detail));
            var buttons = d.VisibleButtons();
            var shown = "[" + string.Join(", ", buttons) + "]";
            if (Buttons != null)
                Row("buttons", "[" + string.Join(", ", Buttons) + "]", shown, Buttons.All(buttons.Contains));
            if (NoButtons != null)
                Row("no buttons", "[" + string.Join(", ", NoButtons) + "]", shown, !NoButtons.Any(buttons.Contains));
            Same("routeLine", RouteLine, d.RouteLineVisible());
            Same("routeFloor", RouteFloor, d.Plan?.Route != null ? d.Plan.Floor : 0);
            Same("connector", Connector, d.ConnectorName());
            Same("routeStart", RouteStart, d.NamePoint(d.Plan?.Route?.FirstOrDefault(), d.Plan?.Route != null));
            Same("endPin", EndPin, d.NamePoint(d.Plan?.Route?.LastOrDefault(), d.Plan?.Route != null));
            Same("state", State, d.Session?.State);
            if (Result != null)
            {
                var json = d.Session?.ResultJson ?? "none";
                Row("result", Result, json, json.Contains(Result));
            }
            if (Log != null)
            {
                var line = d.Logs.FirstOrDefault(l => l.Contains(Log));
                Row("log", Log, line ?? "absent", line != null);
            }
            foreach (var (what, expected, actual) in Also)
            {
                var value = actual(d);
                Row(what, expected, value, value == expected);
            }
            return rows;
        }

        static bool Like(string actual, string pattern) => actual != null && (pattern.Contains('*')
            ? Regex.IsMatch(actual, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.Singleline)
            : actual == pattern);
    }

    /// <summary>One results.json row.</summary>
    [Serializable]
    public sealed class FlowResult
    {
        public string scenario;
        public string spec;
        public string checkpoint;
        public string expected;
        public string actual;
        public bool pass;
        public string png;
    }

    public static class FlowRegistry
    {
        /// <summary>Every non-abstract <see cref="FlowScenario"/> in this assembly, by id.</summary>
        public static List<FlowScenario> All() => typeof(FlowScenario).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(FlowScenario).IsAssignableFrom(t))
            .Select(t => (FlowScenario)Activator.CreateInstance(t))
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

        /// <summary>
        /// Runs one scenario. With <paramref name="captureRoot"/> (project root) each checkpoint also writes
        /// docs/pr-captures/115-flow/&lt;id&gt;/&lt;nn&gt;-&lt;name&gt;.png; without it nothing renders.
        /// A step that throws ends the scenario with one failed "error" row.
        /// </summary>
        public static List<FlowResult> Run(FlowScenario scenario, string captureRoot = null)
        {
            var results = new List<FlowResult>();
            using var driver = new FlowDriver(scenario, captureRoot);
            var n = 0;
            var step = "steps";
            try
            {
                foreach (var next in scenario.Steps())
                {
                    step = next.Name;
                    if (next.Expect == null)
                    {
                        next.Run(driver);
                        continue;
                    }
                    n++;
                    var rows = next.Expect.Evaluate(driver);
                    var view = driver.View;
                    // Failing rows carry the HUD context, so a red row explains itself without a rerun.
                    var context = rows.All(r => r.Pass) ? "" : $" | hud {view?.State} \"{view?.Title}\" / \"{view?.Detail}\" buttons [{string.Join(", ", driver.VisibleButtons())}]";
                    results.Add(new FlowResult
                    {
                        scenario = scenario.Id,
                        spec = scenario.Spec,
                        checkpoint = $"{n:00}-{next.Name}",
                        expected = string.Join("; ", rows.Select(r => $"{r.What}={r.Expected}")),
                        actual = string.Join("; ", rows.Select(r => (r.Pass ? "" : "✗ ") + $"{r.What}={r.Actual}")) + context,
                        pass = rows.All(r => r.Pass),
                        png = driver.Capture($"{n:00}-{next.Name}", rows.All(r => r.Pass)),
                    });
                }
            }
            catch (Exception error)
            {
                n++;
                var name = $"{n:00}-error";
                var cause = error is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : error;
                var frames = (cause.StackTrace ?? "").Split('\n').Select(f => f.Trim()).Where(f => f.Length > 0).Take(3);
                var message = $"{cause.GetType().Name}: {cause.Message} @ {string.Join(" < ", frames)}";
                string png = null;
                try { png = driver.Capture(name, false); }
                catch (Exception captureError) { message += $" (capture failed: {captureError.Message})"; }
                results.Add(new FlowResult
                {
                    scenario = scenario.Id, spec = scenario.Spec, checkpoint = name,
                    expected = $"step \"{step}\" runs", actual = message, pass = false, png = png,
                });
            }
            return results;
        }
    }
}
