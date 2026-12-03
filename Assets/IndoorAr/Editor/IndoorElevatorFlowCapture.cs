using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IndoorAr.Editor.FlowScenarios;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace IndoorAr.Editor
{
    /// <summary>
    /// Runs the #115 elevator-flow scenarios (Editor/FlowScenarios) against the real runner and writes
    /// docs/pr-captures/115-flow/&lt;scenario&gt;/&lt;nn&gt;-&lt;checkpoint&gt;.png plus results.json.
    /// Unity -batchmode -projectPath &lt;wt&gt; -executeMethod IndoorAr.Editor.IndoorElevatorFlowCapture.Capture -quit
    /// [-flowScenario S09]. Needs graphics (no -nographics). Exits 1 when any checkpoint fails.
    /// </summary>
    public static class IndoorElevatorFlowCapture
    {
        public static void Capture()
        {
            try
            {
                var only = Argument("-flowScenario");
                var scenarios = FlowRegistry.All().Where(s => only == null || s.Id == only).ToList();
                if (scenarios.Count == 0) throw new ArgumentException($"no flow scenario {only}");
                var root = Path.GetDirectoryName(Application.dataPath);
                var folder = Path.Combine(root, FlowDriver.CaptureFolder);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

                var results = new List<FlowResult>();
                foreach (var scenario in scenarios)
                {
                    var stale = Path.Combine(folder, scenario.Id);
                    if (Directory.Exists(stale)) Directory.Delete(stale, true);
                    var rows = FlowRegistry.Run(scenario, root);
                    foreach (var row in rows)
                        Debug.Log($"[Flow] {(row.pass ? "PASS" : "FAIL")} {row.scenario} {row.checkpoint} " +
                            $"expected: {row.expected} actual: {row.actual}");
                    results.AddRange(rows);
                }

                // Keep rows of scenarios not run this time, so single-scenario runs merge.
                var file = Path.Combine(folder, "results.json");
                var ran = new HashSet<string>(scenarios.Select(s => s.Id));
                var kept = File.Exists(file)
                    ? JsonUtility.FromJson<Rows>("{\"rows\":" + File.ReadAllText(file) + "}").rows.Where(r => !ran.Contains(r.scenario))
                    : Enumerable.Empty<FlowResult>();
                var all = kept.Concat(results).OrderBy(r => r.scenario, StringComparer.Ordinal).ThenBy(r => r.checkpoint, StringComparer.Ordinal);
                Directory.CreateDirectory(folder);
                File.WriteAllText(file, "[\n  " + string.Join(",\n  ", all.Select(r => JsonUtility.ToJson(r))) + "\n]\n");

                var failed = results.Count(r => !r.pass);
                foreach (var scenario in scenarios)
                {
                    var rows = results.Where(r => r.scenario == scenario.Id).ToList();
                    Debug.Log($"[Flow] {scenario.Id} {(rows.All(r => r.pass) ? "PASS" : "FAIL")} {rows.Count(r => r.pass)}/{rows.Count} checkpoints");
                }
                Debug.Log($"[Flow] done: {results.Count - failed}/{results.Count} checkpoints pass, results {file}");
                EditorApplication.Exit(failed == 0 ? 0 : 1);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(2);
            }
        }

        static string Argument(string name)
        {
            var args = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        [Serializable]
        sealed class Rows
        {
            public FlowResult[] rows;
        }
    }
}
