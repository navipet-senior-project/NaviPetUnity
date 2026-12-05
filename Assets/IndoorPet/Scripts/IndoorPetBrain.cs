using System;
using System.Globalization;

namespace IndoorPet
{
    public enum Phase { Scanning, Guiding, Arrived, Hidden }
    public enum Mood { Idle, Happy, Worried, Celebrate }
    public enum Reaction { None, Wiggle, Squash, Spin, Puff, Flop }

    public struct PetInput
    {
        public Phase Phase;
        public string Title;
        public string Detail;
        public string Distance;
        public int TurnSide;
        public bool OffRoute;
        public bool TurnAround;
        public bool NearDestination;
        public bool FloorChangeNeeded;
        public string DestinationRoom;
        public bool DestinationAbove;
        public float StairsM;
        public float ElevatorM;
        public bool StepFree;
        public string ConnectorUsed;
    }

    public struct PetOutput
    {
        public string BubbleTitle;
        public string BubbleLine;
        public bool IsQuip;
        public Mood Mood;
        public int Point;
        public bool Swimming;
        public bool ShowPick;
        public string PickStairsLabel;
        public string PickElevatorLabel;
        public string Closer;
        public bool ShowSwitch;
        public string SwitchLabel;
        public string ConnectorChoice;
        public Reaction Reaction;
        public bool Wave;
    }

    public sealed class IndoorPetBrain
    {
        const string Stairs = IndoorAr.IndoorRoutePlan.Stairs;
        const string Elevator = IndoorAr.IndoorRoutePlan.Elevator;
        const float StraightWaveSeconds = 25f; // inside the 20–30 s the design asks for

        static readonly (string Title, Reaction Reaction)[] Quips =
        {
            ("Hehe, that tickles!", Reaction.Wiggle),
            ("Boop received.", Reaction.Squash),
            ("Okay, that's kinda funny.", Reaction.Spin),
            ("Eyes on the hallway, please.", Reaction.Puff),
            ("Don't poke me anymore! 😤", Reaction.Puff),
            ("Fine. I'm a rug now.", Reaction.Flop),
        };

        float _secondsSincePoke = float.PositiveInfinity;
        int _pokeCount;
        bool _pokePending;
        string _choice;
        Phase _phase;
        float _straightSeconds;
        bool _guided;

        public void Poke()
        {
            _pokeCount = _secondsSincePoke >= 6f ? 1 : Math.Min(_pokeCount + 1, Quips.Length);
            _secondsSincePoke = 0f;
            _pokePending = true;
        }

        public PetOutput Step(PetInput input, float dt)
        {
            var poked = _pokePending;
            _pokePending = false;
            if (!poked) _secondsSincePoke += dt;
            var isQuip = _secondsSincePoke < 2.4f;
            var quip = isQuip ? Quips[_pokeCount - 1] : default;
            // Guidance waves once per session; a relocalize blip back into Guiding stays quiet.
            var entered = input.Phase != _phase && (input.Phase == Phase.Arrived || input.Phase == Phase.Guiding && !_guided);
            _guided |= input.Phase == Phase.Guiding;
            _phase = input.Phase;
            _straightSeconds = input.Phase == Phase.Guiding && input.TurnSide == 0 ? _straightSeconds + dt : 0f;
            var wave = entered || poked && _pokeCount == 1 || _straightSeconds >= StraightWaveSeconds;
            if (wave) _straightSeconds = 0f;
            var hasStairs = float.IsFinite(input.StairsM);
            var hasElevator = float.IsFinite(input.ElevatorM);
            if (!input.FloorChangeNeeded || input.StepFree
                || (_choice == Stairs && !hasStairs) || (_choice == Elevator && !hasElevator))
            {
                _choice = null;
            }

            if (_choice == null && input.FloorChangeNeeded && !input.StepFree) Choose(input.ConnectorUsed);

            var canOfferBoth = input.Phase == Phase.Guiding && input.FloorChangeNeeded && !input.StepFree && hasStairs && hasElevator;
            var showPick = canOfferBoth && _choice == null;
            var showSwitch = canOfferBoth && _choice != null;
            var closer = showPick ? (input.ElevatorM < input.StairsM ? Elevator : Stairs) : null;
            var title = input.Title;
            var detail = input.Detail;
            if (showPick)
            {
                title = $"Room {input.DestinationRoom} is {(input.DestinationAbove ? "upstairs" : "downstairs")}";
                detail = closer == Stairs
                    ? "Elevator or stairs? The stairs are closer."
                    : "Elevator or stairs? The elevator is closer.";
            }

            return new PetOutput
            {
                BubbleTitle = isQuip ? quip.Title : title,
                BubbleLine = isQuip ? StillGuidance(title, showPick ? detail : input.Distance ?? detail) : detail,
                IsQuip = isQuip,
                Mood = input.Phase switch
                {
                    Phase.Arrived => Mood.Celebrate,
                    Phase.Scanning => Mood.Worried,
                    _ when input.OffRoute || input.TurnAround => Mood.Worried,
                    _ when showPick || input.NearDestination => Mood.Happy,
                    _ => Mood.Idle,
                },
                Point = showPick ? 0 : input.TurnSide,
                Swimming = input.Phase == Phase.Guiding && !input.TurnAround,
                ShowPick = showPick,
                PickStairsLabel = showPick ? ConnectorLabel("Stairs", input.StairsM) : null,
                PickElevatorLabel = showPick ? ConnectorLabel("Elevator", input.ElevatorM) : null,
                Closer = closer,
                ShowSwitch = showSwitch,
                SwitchLabel = showSwitch ? (_choice == Stairs ? "Switch to elevator" : "Switch to stairs") : null,
                ConnectorChoice = _choice,
                Reaction = poked ? quip.Reaction : Reaction.None,
                Wave = wave,
            };
        }

        public void Choose(string connector)
        {
            if (connector == Stairs || connector == Elevator) _choice = connector;
        }

        public void SwitchConnector()
        {
            if (_choice != null) _choice = _choice == Stairs ? Elevator : Stairs;
        }

        static string ConnectorLabel(string label, float meters) =>
            label + " · " + Math.Round(meters * 3.28084, MidpointRounding.AwayFromZero)
                .ToString(CultureInfo.InvariantCulture) + " ft";

        static string StillGuidance(string title, string detail) =>
            "Still: " + title?.ToLowerInvariant() + (string.IsNullOrEmpty(detail) ? "" : " · " + detail);
    }
}
