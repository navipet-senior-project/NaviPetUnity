using System;
using System.Collections.Generic;
using System.IO;
using IndoorAr;
using NUnit.Framework;
using UnityEngine;

// Replays two real VEC recordings (one iPhone, stairs and elevator, 1→5 and 5→1) through the floor fusion.
// tools/vec-pressure-fixture.py labels each sample from its pressure trace.
public class IndoorVecPressureReplayTests
{
    static readonly string[] ExpectedFloorText =
    {
        "You're on the 1st floor", "You're on the 2nd floor", "You're on the 3rd floor",
        "You're on the 4th floor", "You're on the 5th floor",
    };

    [Serializable]
    class Sample
    {
        public long elapsedMs;
        public float deltaHpa;
        public int pressureFloor;
        public string phase;
    }

    [Serializable]
    class Run
    {
        public string platform;
        public Sample[] samples;
    }

    [Serializable]
    class Runs
    {
        public Run[] runs;
    }

    static Run[] Load() => JsonUtility.FromJson<Runs>("{\"runs\":" + File.ReadAllText(
        Path.Combine(Application.dataPath, "IndoorAr/Tests/EditMode/Fixtures/vec_pressure_runs.json")) + "}").runs;

    [Test]
    public void FixtureHoldsBothRunsWithPressureLabels()
    {
        var runs = Load();
        Assert.AreEqual(2, runs.Length);
        Assert.AreEqual(402, runs[0].samples.Length);
        Assert.AreEqual(413, runs[1].samples.Length);
        Assert.AreEqual((1, 5), (runs[0].samples[0].pressureFloor, runs[0].samples[^1].pressureFloor));
        Assert.AreEqual((5, 1), (runs[1].samples[0].pressureFloor, runs[1].samples[^1].pressureFloor));
        var validPhases = new[] { "settled", "up", "down" };
        foreach (var run in runs)
        {
            Assert.AreEqual("ios", run.platform);
            foreach (var sample in run.samples) CollectionAssert.Contains(validPhases, sample.phase);
        }
    }

    [TestCase(0, new[] { 1, 2, 3, 4, 5 })]
    [TestCase(1, new[] { 5, 4, 3, 2, 1 })]
    public void SettledFloorsCountEveryStorey(int run, int[] expected)
    {
        var floors = new List<int>();
        Replay(Load()[run], (fusion, _, nowS) =>
        {
            var floor = fusion.Floor(nowS);
            if (floor <= 0 || (floors.Count > 0 && floors[^1] == floor)) return;
            floors.Add(floor);
            var view = LiveDoorHud.Compose(new IndoorGuidanceFrame { CurrentFloor = floor, FloorTrend = fusion.Trend(nowS) });
            Assert.AreEqual(ExpectedFloorText[floor - 1], view.CurrentFloorText);
            Assert.IsNull(view.FloorTrendText);
        });
        CollectionAssert.AreEqual(expected, floors);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void EachTravelPhaseShowsItsTrend(int run)
    {
        // One entry per contiguous up/down phase: its label and every trend seen during it.
        var phases = new List<(string Phase, HashSet<IndoorFloorTrend> Seen)>();
        var previous = "settled";
        Replay(Load()[run], (fusion, sample, nowS) =>
        {
            if (sample.phase != "settled")
            {
                if (sample.phase != previous) phases.Add((sample.phase, new HashSet<IndoorFloorTrend>()));
                var trend = fusion.Trend(nowS);
                phases[^1].Seen.Add(trend);
                var view = LiveDoorHud.Compose(new IndoorGuidanceFrame { CurrentFloor = fusion.Floor(nowS), FloorTrend = trend });
                var expected = trend == IndoorFloorTrend.None ? null : sample.phase == "up" ? "Moving up" : "Moving down";
                Assert.AreEqual(expected, view.FloorTrendText, $"At {sample.elapsedMs} ms");
            }
            previous = sample.phase;
        });
        Assert.AreEqual(4, phases.Count);
        foreach (var (phase, seen) in phases)
        {
            var match = phase == "up" ? IndoorFloorTrend.Up : IndoorFloorTrend.Down;
            var opposite = phase == "up" ? IndoorFloorTrend.Down : IndoorFloorTrend.Up;
            Assert.IsTrue(seen.Contains(match), $"{phase} phase never showed {match}");
            Assert.IsFalse(seen.Contains(opposite), $"{phase} phase showed {opposite}");
        }
    }

    // Anchors on the run's first floor as a pose fix would (retried until pressure is settled), then feeds every sample.
    static void Replay(Run run, Action<IndoorFloorFusion, Sample, double> afterSample)
    {
        var fusion = new IndoorFloorFusion();
        var firstFloor = run.samples[0].pressureFloor;
        foreach (var sample in run.samples)
        {
            var nowS = sample.elapsedMs / 1000.0;
            fusion.OnPressure(sample.deltaHpa, nowS, nowS);
            if (!fusion.Barometer.HasAnchor) fusion.OnPoseFix(firstFloor, nowS);
            afterSample(fusion, sample, nowS);
        }
    }
}
