using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Core.State;

namespace Game.Net
{
    /// <summary>
    /// Every timer in GameState (shop/augment/draft deadlines, the interlude
    /// reveal, the post-combat turn beat, hand-choice deadlines) is a wall-clock
    /// stamp written by the HOST's clock. The guest compares them against its
    /// own clock — so a guest PC whose clock is a minute behind would show
    /// "next turn in 60", hold its turn actions and not open the shop for a
    /// minute. This moves each received stamp onto the guest's clock instead.
    ///
    /// The skew is estimated from StateUpdateMessage.HostUtcTicks: each arrival
    /// measures (guest clock − host clock) + one-way network delay, and the
    /// smallest of the recent samples is the best estimate (it had the least
    /// delay in it). Whatever delay remains just makes a guest countdown end a
    /// few milliseconds after the host's — the host's clock still decides.
    /// </summary>
    public sealed class ClockSkew
    {
        private const int Window = 20;
        private readonly Queue<long> _samples = new Queue<long>();

        /// <summary>The current estimate of (guest clock − host clock).</summary>
        public TimeSpan Skew { get; private set; }

        /// <summary>Feeds one host timestamp in; returns the updated estimate.</summary>
        public TimeSpan Observe(long hostUtcTicks)
        {
            if (hostUtcTicks <= 0) return Skew;   // nothing to go on: assume the clocks agree
            _samples.Enqueue(DateTime.UtcNow.Ticks - hostUtcTicks);
            if (_samples.Count > Window) _samples.Dequeue();
            Skew = TimeSpan.FromTicks(_samples.Min());
            return Skew;
        }
    }

    public static class ClockSync
    {
        // Every public DateTime? stamp on GameState and Player, found once by
        // reflection — so a timer added later is moved too, with no list to update.
        private static readonly MemberInfo[] StateStamps = StampsOf(typeof(GameState));
        private static readonly MemberInfo[] PlayerStamps = StampsOf(typeof(Player));

        /// <summary>Moves every host-clock stamp in <paramref name="state"/> by
        /// <paramref name="skew"/> (guest − host), onto the guest's clock.</summary>
        public static void Rebase(GameState state, TimeSpan skew)
        {
            if (state == null || skew == TimeSpan.Zero) return;
            Shift(state, StateStamps, skew);
            if (state.Players == null) return;
            foreach (var player in state.Players)
                if (player != null) Shift(player, PlayerStamps, skew);
        }

        private static MemberInfo[] StampsOf(Type type)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            var properties = type.GetProperties(flags)
                .Where(p => p.PropertyType == typeof(DateTime?) && p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0);
            var fields = type.GetFields(flags)
                .Where(f => f.FieldType == typeof(DateTime?) && !f.IsInitOnly);
            return properties.Cast<MemberInfo>().Concat(fields).ToArray();
        }

        private static void Shift(object target, MemberInfo[] stamps, TimeSpan by)
        {
            foreach (var member in stamps)
            {
                if (member is PropertyInfo p)
                {
                    var value = (DateTime?)p.GetValue(target);
                    if (value.HasValue) p.SetValue(target, (DateTime?)(value.Value + by));
                }
                else if (member is FieldInfo f)
                {
                    var value = (DateTime?)f.GetValue(target);
                    if (value.HasValue) f.SetValue(target, (DateTime?)(value.Value + by));
                }
            }
        }
    }
}
