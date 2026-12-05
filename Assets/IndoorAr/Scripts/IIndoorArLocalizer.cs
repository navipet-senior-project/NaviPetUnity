using System;
using UnityEngine;

namespace IndoorAr
{
    /// <summary>Localization operations used by IndoorArRunner.</summary>
    public interface IIndoorArLocalizer
    {
        event Action Authenticated;
        /// <summary>true when the failure was no network, false for rejected credentials or any other auth error.</summary>
        event Action<bool> AuthFailed;
        /// <summary>One single-frame attempt started; an upper bound on real VPS calls.</summary>
        event Action<int> AttemptStarted;
        event Action<float?> Localized;
        /// <summary>An attempt answered without a pose. The session may retry early on it.</summary>
        event Action<int> NotLocalized;
        /// <summary>A fallback pose was found, before any candidate validation.</summary>
        event Action<Transform, string, float?> CandidateLocalized;

        Func<Transform, bool> CandidatePoseValidator { set; }
        /// <summary>Confidence of the candidate now offered to CandidatePoseValidator; null when the answer had none.</summary>
        float? LastConfidence => null;
        Func<MultiSetHint?> HintProvider { set; }
        bool FallbackAvailable { get; }
        string FallbackStatus { get; }

        /// <summary>Transform at the MapSet origin; the SDK moves it on every localization.</summary>
        Transform MapSpace { get; }
        string MapCode { get; }
        /// <summary>Short hash of the map codes behind the last pose, or "unavailable". Never the code itself.</summary>
        string LastMapHash => "unavailable";

        void Authenticate();
        /// <summary>Starts one localization attempt against MapCode in MapSet mode.</summary>
        void Localize();
        /// <summary>Starts an elevator-exit fix and requests VPS without a sign hold.</summary>
        void LocalizeElevatorExit();
        void AbandonPending();
        void DropQueuedFallback();
        void StopFallback();
    }
}
