namespace Game.Core.MatchEvents
{
    /// <summary>
    /// One match event: something that just happens to BOTH players when an
    /// event rotation ends (see Rotation.InterludeCycle) — no input, unless it gives out a pack.
    ///
    /// Same shape as LaneDefinition: plain additive fields rather than an effect
    /// engine. Each field is one ingredient and an event is whatever combination
    /// it sets, so a new event is usually just a new entry in MatchEventCatalog
    /// (e.g. a "Windfall" with CardsDrawnByEach = 1 and MaxEnergyGainedByEach = 1).
    /// A genuinely new KIND of effect is one new field here plus its few lines
    /// in CommandResolver.ResolveMatchEvent.
    /// </summary>
    public class MatchEventDefinition
    {
        public string Id;
        public string DisplayName;
        public string Description;

        /// <summary>Cards every player draws. The hand cap and the empty-deck
        /// conjure apply, exactly as they do to any other draw.</summary>
        public int CardsDrawnByEach;

        /// <summary>Permanent max-energy growth for every player — the same kind
        /// of +1 a combat's energy block gives, and usable immediately.</summary>
        public int MaxEnergyGainedByEach;

        /// <summary>Wipe every lane's effect, then deal a fresh set exactly the
        /// way match start does.</summary>
        public bool RerollLanes;

        /// <summary>Id of a pack every player opens for free, there and then: the
        /// one kind of event that waits for input, until both are done with theirs
        /// or the timer runs out. Null = none.</summary>
        public string FreePackForEach;
    }
}
