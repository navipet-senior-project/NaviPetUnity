# Builds Assets/IndoorAr/Tests/EditMode/Fixtures/vec_pressure_runs.json from the pressure recorder export.
# Usage: python3 tools/vec-pressure-fixture.py recording.json 1 5 > Assets/IndoorAr/Tests/EditMode/Fixtures/vec_pressure_runs.json
# (one start floor per run: the VEC runs went 1->5 and 5->1).
# Labels come from pressure only; the floor the walker tapped is dropped. A plateau is >=10 s of samples within
# 0.06 hPa (the barometer's settle window and range). Each plateau-to-plateau change of at least 0.30 hPa must be one
# storey (below 0.75 hPa). Samples between plateaus carry the floor of the last settled level.
import json
import sys

SETTLE_S, RANGE_HPA, MOVE_HPA, MAX_STEP_HPA = 10.0, 0.06, 0.30, 0.75

with open(sys.argv[1], encoding="utf-8") as recording:
    runs = json.load(recording)
start_floors = [int(f) for f in sys.argv[2:]]
assert len(start_floors) == len(runs), "give one start floor per run"

out = []
for run, floor in zip(runs, start_floors):
    s = run["samples"]
    n = len(s)
    t = [x["elapsedMs"] / 1000 for x in s]
    p = [x["deltaHpa"] for x in s]
    # Mark every sample covered by a stable window. Overlapping windows can follow slow drift.
    settled = [False] * n
    for a in range(n):
        b, lo, hi = a, p[a], p[a]
        while b + 1 < n and max(hi, p[b + 1]) - min(lo, p[b + 1]) <= RANGE_HPA:
            b += 1
            lo, hi = min(lo, p[b]), max(hi, p[b])
        if t[b] - t[a] >= SETTLE_S:
            settled[a:b + 1] = [True] * (b + 1 - a)
    assert settled[0] and settled[-1], "run must start and end settled"

    labels, level, gap_start = [None] * n, None, None
    i = 0
    while i < n:
        j = i
        while j + 1 < n and settled[j + 1] == settled[i]:
            j += 1
        if not settled[i]:
            gap_start = i
        else:
            seg = sorted(p[i:j + 1])
            new_level = seg[len(seg) // 2]
            phase = "settled"  # a posture shift between two plateaus on one floor
            if level is not None and abs(new_level - level) >= MOVE_HPA:
                assert abs(new_level - level) < MAX_STEP_HPA, f"change {new_level - level:.3f} hPa is not one storey"
                phase = "up" if new_level < level else "down"  # pressure falls going up
            if gap_start is not None:
                labels[gap_start:i] = [(floor, phase)] * (i - gap_start)
                gap_start = None
            floor += {"up": 1, "down": -1}.get(phase, 0)
            level = new_level
            labels[i:j + 1] = [(floor, "settled")] * (j + 1 - i)
        i = j + 1

    out.append((run["platform"], [
        {"elapsedMs": x["elapsedMs"], "deltaHpa": x["deltaHpa"], "pressureFloor": f, "phase": ph}
        for x, (f, ph) in zip(s, labels)]))

print("[\n" + ",\n".join(
    '{"platform":%s,"samples":[\n' % json.dumps(platform)
    + ",\n".join(json.dumps(x, separators=(",", ":")) for x in samples) + "\n]}" for platform, samples in out) + "\n]")
