using System;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    // Own non-editor asmdef (UNITY_EDITOR-only, never in builds): Unity refuses AddComponent for editor-assembly scripts.
    /// <summary>Scripted localizer for flow scenarios: answers only when a step tells it to (after the first pin).</summary>
    public sealed class FlowFakeLocalizer : MonoBehaviour, IIndoorArLocalizer
    {
        public event Action Authenticated;
        public event Action<bool> AuthFailed;
        public event Action<int> AttemptStarted;
        public event Action<float?> Localized;
        public event Action<int> NotLocalized;
        public event Action<Transform, string, float?> CandidateLocalized;
        public Func<Transform, bool> CandidatePoseValidator { get; set; }
        public Func<MultiSetHint?> HintProvider { get; set; }
        public float? LastConfidence { get; private set; }
        public bool FallbackAvailable => true;
        public string FallbackStatus => "available";
        public Transform MapSpace { get; set; }
        public string MapCode => "MSET_XTBY7AM7ZK77";
        public int AttemptCount { get; private set; }
        public int LastAttemptId { get; private set; }
        public int ElevatorExitCalls { get; private set; }
        /// <summary>When false, Localize succeeds at once at the current map pose.</summary>
        public bool DeferAnswer;

        public void Authenticate() => Authenticated?.Invoke();

        public void Localize()
        {
            LastAttemptId = ++AttemptCount;
            HintProvider?.Invoke();
            AttemptStarted?.Invoke(LastAttemptId);
            if (!DeferAnswer) CompleteLocalized(.73f);
        }

        public void LocalizeElevatorExit()
        {
            ElevatorExitCalls++;
            Localize();
        }

        public void CompleteLocalized(float? confidence)
        {
            CandidateLocalized?.Invoke(MapSpace, "unavailable", confidence);
            Localized?.Invoke(confidence);
        }

        public void CompleteWithoutPose() => NotLocalized?.Invoke(LastAttemptId);

        /// <summary>A VPS pose: the runner validates it, then the map moves to it.</summary>
        public void CompleteCandidate(Transform candidate, float confidence)
        {
            LastConfidence = confidence;
            CandidateLocalized?.Invoke(candidate, "unavailable", confidence);
            if (CandidatePoseValidator?.Invoke(candidate) != true)
            {
                CompleteWithoutPose();
                return;
            }
            MapSpace.SetPositionAndRotation(candidate.position, candidate.rotation);
            Localized?.Invoke(confidence);
        }

        public void AbandonPending() { }
        public void DropQueuedFallback() { }
        public void StopFallback() { }
    }
}
