using System;
using System.Collections;
using System.Collections.Generic;
using Game.Core.Events;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// Plays an event batch out on the board instead of snapping straight to the
    /// result — simple tweens, nothing fancy, just enough that you can follow
    /// what happened:
    ///
    ///   1. On the board AS IT STOOD (before the redraw): the "COMBAT" beat, each
    ///      swing as a lunge at its target, hit flashes + damage / heal numbers,
    ///      hero jolts, deaths fading out, and the opponent's spells shown as cast.
    ///   2. Redraw to the new state.
    ///   3. On the NEW board: cards put back on top / the bottom of a deck or
    ///      discarded fly off, drawn cards fly in from the deck, played guys pop
    ///      into their slot (the opponent's fly in from their hand), guys that
    ///      moved slide over from their old slot, cards shuffled into a deck fly
    ///      onto the pile.
    ///
    /// The rules never wait for any of this — the state is already final. While a
    /// batch plays the board ignores clicks, and every Redraw anyone asks for is
    /// held until the end (GameController.Redraw → RequestRedraw). Batches that
    /// arrive mid-play queue up and play faster to catch up. Everything is
    /// null-safe against views destroyed under it, and a watchdog gives up on a
    /// sequence that somehow runs long, so the board can never get stuck.
    /// </summary>
    public class BoardAnimator : MonoBehaviour
    {
        // ---- Timings in seconds (easily changeable) ----
        const float CombatIntroPause = 0.45f;   // "COMBAT" popup before the first swing
        const float EventReadPause = 0.6f;       // a match event's banner, before its effects land
        const float LungeOutTime = 0.13f;
        const float SpillTime = 0.3f;            // one hop of overkill's excess (front guy → back guy → hero)
        const float LungeBackTime = 0.16f;
        const float LungeReach = 0.35f;          // fraction of the way to the target...
        const float LungeMaxPx = 70f;            // ...but never further than this
        const float BetweenSwingsPause = 0.12f;
        const float NewLanePause = 0.12f;        // extra beat when combat moves on a lane
        const float HitTime = 0.22f;
        const float DeathTime = 0.38f;
        const float FloatTextTime = 0.85f;
        const float FloatTextRise = 46f;
        const float BuffTextLift = 36f;          // px: a "+5/+0" starts this far above a "-3" landing with it
        const float SpellFlyTime = 0.22f;        // every spell: out of the caster's hand to the side of the board...
        const float SpellAimTime = 0.18f;        // ...a line shoots to its target...
        const float SpellHoldTime = 0.8f;        // ...held this long, then its effects land as it fades
        const float SpellRevealScale = 0.75f;
        static readonly Vector2 SpellRevealSpot = new Vector2(0.13f, 0.55f);   // left of the lanes: never covers the target
        const float DrawFlyTime = 0.32f;
        const float DrawStagger = 0.1f;
        const float ToDeckTime = 0.4f;
        const float DiscardTime = 0.45f;
        const float PlayPopTime = 0.22f;
        const float OpponentPlayFlyTime = 0.3f;
        const float PlacedStagger = 0.08f;       // several guys put on the board at once: the next sets off this soon after
        const float MoveSlideTime = 0.35f;       // a guy already on the board changing slots
        const float GoldPulseTime = 0.16f;       // the goldgen guy bumps...
        const float CoinFlyTime = 0.45f;         // ...and a coin arcs to its hero
        const float GoldStagger = 0.18f;
        const float BacklogSpeedUp = 2.5f;       // batches queued behind this one: hurry
        const int RelaxedSwingCount = 8;         // a combat with more swings than this plays faster...
        const float MaxCombatSpeedUp = 2.5f;     // ...up to this much, so a full board stays a few seconds
        const float WatchdogSeconds = 15f;       // one batch running this long = give up, snap to state

        static readonly Color DamageColor = new Color(1f, 0.36f, 0.32f);
        static readonly Color HealColor = new Color(0.46f, 0.9f, 0.56f);
        static readonly Color GoldColor = new Color(1f, 0.82f, 0.35f);
        static readonly Color TopColor = new Color(1f, 0.82f, 0.35f);
        static readonly Color BottomColor = new Color(0.45f, 0.72f, 1f);
        static readonly Color CombatColor = new Color(1f, 0.55f, 0.3f);
        static readonly Color TutorColor = new Color(0.78f, 0.5f, 1f);
        static readonly Color OverkillColor = new Color(1f, 0.45f, 0.2f);
        static readonly Color DodgeColor = new Color(0.72f, 0.88f, 1f);
        static readonly Color SpellTargetColor = new Color(1f, 0.85f, 0.3f);

        BoardView _board;
        Action _redraw;
        readonly Queue<(List<GameEvent> events, Action afterFight)> _queue = new Queue<(List<GameEvent>, Action)>();
        bool _running;
        bool _redrawPending;
        float _batchStartedAt;
        float _batchSpeed = 1f;
        float _parallelUntil;   // when the last fire-and-forget tween finishes
        readonly List<GameObject> _rings = new List<GameObject>();   // spell-target rings (live on board views, not the fx layer)

        public bool IsBusy => _running;

        public void Init(BoardView board) => _board = board;

        /// <summary>The real redraw (GameController's), run at the right moment of each batch.</summary>
        public void SetRedraw(Action redraw) => _redraw = redraw;

        /// <summary>Someone wanted a redraw mid-animation: do it once we're done.</summary>
        public void RequestRedraw() => _redrawPending = true;

        float Speed => _batchSpeed * (_queue.Count > 0 ? BacklogSpeedUp : 1f);

        /// <summary>Does this batch have anything to show on the board?</summary>
        public static bool IsWorthAnimating(List<GameEvent> events)
        {
            foreach (var e in events)
            {
                switch (e)
                {
                    case CardAttackedEvent _:
                    case CardDamagedEvent _:
                    case CardDodgedEvent _:
                    case CardDiedEvent _:
                    case CardHealedEvent _:
                    case PlayerDamagedEvent _:
                    case PlayerHealedEvent _:
                    case PlayerLostHealthEvent _:
                    case SpellCastEvent _:
                    case CardPlayedEvent _:
                    case CardMovedEvent _:
                    case CardDrawnEvent _:
                    case CardConjuredEvent _:
                    case CardTutoredEvent _:
                    case CardPutOnTopOfDeckEvent _:
                    case CardPutOnBottomOfDeckEvent _:
                    case CardDiscardedEvent _:
                    case CardAddedToDeckEvent _:
                    case CardPlacedOnBoardEvent _:
                        return true;
                    case GoldGainedEvent g when g.SourceCardId >= 0:   // goldgen / goldsteal
                        return true;
                }
            }
            return false;
        }

        /// <param name="afterFight">Runs once the old-board part (the fight, the spell)
        /// has played — e.g. the combat summary line, so it never reads ahead of the fight.</param>
        public void Enqueue(List<GameEvent> events, Action afterFight = null)
        {
            _queue.Enqueue((events, afterFight));
            if (_running) return;
            _running = true;   // before StartCoroutine: it runs up to its first yield right now
            _board.SetInputBlocked(true);
            StartCoroutine(Run());
        }

        /// <summary>Drops everything in flight (leaving the match, or the watchdog).</summary>
        public void Cancel(bool redraw = false)
        {
            StopAllCoroutines();
            _queue.Clear();
            _running = false;
            _parallelUntil = 0f;
            _board.ClearFx();
            foreach (var ring in _rings) if (ring != null) Destroy(ring);
            _rings.Clear();
            _board.SetInputBlocked(false);
            _redrawPending = false;
            if (redraw) _redraw?.Invoke();   // views may be mid-tween / hidden: rebuild them clean
        }

        void Update()
        {
            if (_running && Time.unscaledTime - _batchStartedAt > WatchdogSeconds)
            {
                Debug.LogWarning("BoardAnimator: a sequence ran too long — snapping to the current state.");
                Cancel(redraw: true);
            }
        }

        IEnumerator Run()
        {
            while (_queue.Count > 0)
            {
                _batchStartedAt = Time.unscaledTime;
                var (events, afterFight) = _queue.Dequeue();
                yield return PlayBatch(events, afterFight);
            }
            _running = false;
            _board.SetInputBlocked(false);
            if (_redrawPending)
            {
                _redrawPending = false;
                _redraw?.Invoke();
            }
        }

        IEnumerator PlayBatch(List<GameEvent> events, Action afterFight)
        {
            int swings = 0;
            foreach (var e in events) if (e is CardAttackedEvent) swings++;
            _batchSpeed = Mathf.Clamp((float)swings / RelaxedSwingCount, 1f, MaxCombatSpeedUp);

            // Cards leaving a hand are lifted onto the fx layer now, while their
            // views still exist — the redraw below would destroy them. A guy that
            // moves keeps its view, so only where it stood has to be remembered.
            var leaving = new Dictionary<int, RectTransform>();
            var movedFrom = new Dictionary<int, Vector3>();
            foreach (var e in events)
            {
                switch (e)
                {
                    case CardPutOnTopOfDeckEvent t: leaving[t.CardInstanceId] = Lift(t.PlayerId, t.CardInstanceId); break;
                    case CardPutOnBottomOfDeckEvent b: leaving[b.CardInstanceId] = Lift(b.PlayerId, b.CardInstanceId); break;
                    case CardDiscardedEvent d: leaving[d.CardInstanceId] = Lift(d.PlayerId, d.CardInstanceId); break;
                    case CardMovedEvent m:
                        var standing = _board.FindCardView(m.CardInstanceId);
                        if (standing != null && !_board.IsInHandView(m.CardInstanceId))
                            movedFrom[m.CardInstanceId] = standing.position;
                        break;
                }
            }

            yield return PlayOnOldBoard(events);
            yield return WaitForParallel();
            afterFight?.Invoke();

            _redrawPending = false;
            _redraw?.Invoke();
            _board.SettleLayout();

            yield return PlayOnNewBoard(events, leaving, movedFrom);
            yield return WaitForParallel();

            foreach (var ghost in leaving.Values)
                if (ghost != null) Destroy(ghost.gameObject);
        }

        // ------------------------------------------------------------------
        // Phase 1: the board as it stood
        // ------------------------------------------------------------------

        IEnumerator PlayOnOldBoard(List<GameEvent> events)
        {
            bool swung = false;
            int lastLane = -1;
            bool deathsPending = false;

            for (int i = 0; i < events.Count; i++)
            {
                var e = events[i];

                // A run of deaths (simultaneous trades) fades together, then one beat.
                if (deathsPending && !(e is CardDiedEvent) && !(e is GoldGainedEvent))
                {
                    yield return Wait(DeathTime);
                    deathsPending = false;
                }

                switch (e)
                {
                    case SlotChangedEvent s when s.SlotType == "Combat" && HasCombat(events):
                        _board.ShowTurnPopup("COMBAT", CombatColor);
                        while (_board.AnnouncementsWaiting) yield return null;   // our popup's turn
                        yield return Wait(CombatIntroPause);
                        break;

                    case EventTriggeredEvent ev:
                        // In order: after the fight that led here, before its effects land.
                        _board.AnnounceMatchEvent(ev.EventId);
                        while (_board.AnnouncementsWaiting) yield return null;
                        yield return Wait(EventReadPause);
                        break;

                    case SpellCastEvent sc when !string.IsNullOrEmpty(sc.DefinitionId):   // both players see it
                        yield return RevealSpell(sc);
                        break;

                    case CardAttackedEvent a:
                        if (swung) yield return Wait(BetweenSwingsPause + (a.LaneIndex != lastLane ? NewLanePause : 0f));
                        swung = true;
                        lastLane = a.LaneIndex;
                        // Every swing that lands at the same moment (both sides of one
                        // round) lunges together, and all their hits land together.
                        int end = VolleyEnd(events, i);
                        yield return Volley(events, i, end);
                        i = end - 1;
                        break;

                    case GoldGainedEvent g when g.GoldGained > 0 && g.SourceCardId >= 0
                                                && _board.FindCardView(g.SourceCardId) != null:
                        yield return GoldGen(_board.FindCardView(g.SourceCardId), g.PlayerId, g.GoldGained);
                        break;

                    case CardDiedEvent died:
                        Die(_board.FindCardView(died.CardInstanceId));
                        deathsPending = true;
                        break;

                    default:
                        Instant(e);
                        break;
                }
            }

            if (deathsPending) yield return Wait(DeathTime);
        }

        /// <summary>The effects that just show where they land, no waiting:
        /// numbers, flashes, hero jolts.</summary>
        void Instant(GameEvent e)
        {
            switch (e)
            {
                case CardDamagedEvent d when d.Amount > 0:
                    Hit(_board.FindCardView(d.CardInstanceId), d.Amount);
                    break;
                case CardDodgedEvent dodged:
                    // No hit flash: the point is that nothing landed.
                    FloatOnCard(dodged.CardInstanceId, "DODGED", DodgeColor);
                    break;
                case CardHealedEvent h when h.Amount > 0:
                    FloatOnCard(h.CardInstanceId, $"+{h.Amount}", HealColor);
                    break;
                case CardBuffedEvent b when b.AttackChange != 0 || b.HealthChange != 0:
                    bool up = b.AttackChange + b.HealthChange > 0;
                    // Lifted: attack gained from being hit lands on the same beat as the hit's number.
                    FloatOnCard(b.CardInstanceId, $"{Signed(b.AttackChange)}/{Signed(b.HealthChange)}", up ? HealColor : DamageColor,
                                BuffTextLift);
                    break;
                case PlayerDamagedEvent pd when pd.Amount > 0:
                    _board.ShakeHero(pd.PlayerId);
                    FloatAt(_board.HeroPoint(pd.PlayerId), $"-{pd.Amount}", DamageColor, 40);
                    break;
                case PlayerLostHealthEvent pl when pl.Amount > 0:
                    FloatAt(_board.HeroPoint(pl.PlayerId), $"-{pl.Amount}", DamageColor, 34);
                    break;
                case PlayerHealedEvent ph when ph.Amount > 0:
                    FloatAt(_board.HeroPoint(ph.PlayerId), $"+{ph.Amount}", HealColor, 36);
                    break;
                case GoldGainedEvent g when g.GoldGained > 0:
                    FloatAt(_board.HeroPoint(g.PlayerId) + Vector3.down * 30f, $"+{g.GoldGained}g", GoldColor, 26);
                    break;
            }
        }

        /// <summary>One past the last event of the volley starting at `start`: the
        /// swings of one lane + wave that land together (each attacker once — its
        /// next swing is the next round), plus the hits they cause. Ends at a death,
        /// another lane/wave, or anything else.</summary>
        static int VolleyEnd(List<GameEvent> events, int start)
        {
            var first = (CardAttackedEvent)events[start];
            var attackers = new HashSet<int> { first.AttackerId };
            int k = start + 1;
            for (; k < events.Count; k++)
            {
                var e = events[k];
                if (e is CardAttackedEvent a)
                {
                    if (a.LaneIndex != first.LaneIndex || a.Wave != first.Wave || !attackers.Add(a.AttackerId)) break;
                    continue;
                }
                if (e is CardDamagedEvent || e is CardDodgedEvent || e is OverkillSpilledEvent || e is PlayerDamagedEvent || e is CardHealedEvent || e is GoldGainedEvent
                    || e is GoldLostEvent || e is CardBuffedEvent || e is HandChoiceRequiredEvent) continue;
                break;
            }
            return k;
        }

        /// <summary>Everyone in the volley jabs toward their target at once; at the
        /// moment of impact every hit in the volley lands; then they all spring back.</summary>
        IEnumerator Volley(List<GameEvent> events, int start, int end)
        {
            var lunges = new List<(RectTransform view, Vector3 home, Vector3 offset)>();
            for (int k = start; k < end; k++)
            {
                if (!(events[k] is CardAttackedEvent a)) continue;
                var attacker = _board.FindCardView(a.AttackerId);
                if (attacker == null) continue;

                Vector3 target;
                var targetView = a.TargetCardId >= 0 ? _board.FindCardView(a.TargetCardId) : null;
                if (targetView != null) target = targetView.position;
                else if (a.TargetPlayerId >= 0) target = _board.HeroPoint(a.TargetPlayerId);
                else target = _board.LanePoint(a.LaneIndex);   // a pierce swing: at the whole lane

                Vector3 home = attacker.localPosition;
                Vector3 toTarget = attacker.parent.InverseTransformPoint(target) - home;
                lunges.Add((attacker, home, toTarget.normalized * Mathf.Min(toTarget.magnitude * LungeReach, LungeMaxPx)));
            }

            yield return Tween(LungeOutTime, t =>
            {
                foreach (var l in lunges)
                    if (l.view != null) l.view.localPosition = l.home + l.offset * EaseOut(t);
            });

            CardAttackedEvent current = null;
            int hop = 0;   // how far down this swing's overkill chain we are
            for (int k = start; k < end; k++)
            {
                switch (events[k])
                {
                    case CardAttackedEvent a:
                        current = a;
                        hop = 0;
                        break;
                    // Overkill: the excess carries on — front guy → back guy → hero.
                    // Each hop flies after the last one lands, and the hit it causes
                    // (the very next event) waits for the orb to arrive.
                    case OverkillSpilledEvent s:
                        GameEvent landing = k + 1 < end && IsSpillLanding(events[k + 1], s) ? events[++k] : null;
                        Spill(s, current?.LaneIndex ?? 0, hop++ * SpillTime, landing);
                        break;
                    default:
                        Instant(events[k]);
                        break;
                }
            }

            yield return Tween(LungeBackTime, t =>
            {
                foreach (var l in lunges)
                    if (l.view != null) l.view.localPosition = l.home + l.offset * (1f - EaseInOut(t));
            });
        }

        /// <summary>Is `e` the hit an overkill spill causes on arrival? (A dodge counts —
        /// it shows on arrival too; armour that ate it all leaves no event at all.)</summary>
        static bool IsSpillLanding(GameEvent e, OverkillSpilledEvent s) => e switch
        {
            CardDamagedEvent d => s.ToCardId >= 0 && d.CardInstanceId == s.ToCardId,
            CardDodgedEvent d => s.ToCardId >= 0 && d.CardInstanceId == s.ToCardId,
            PlayerDamagedEvent p => s.ToCardId < 0 && p.PlayerId == s.ToPlayerId,
            _ => false,
        };

        /// <summary>One hop of overkill's excess: a fiery orb streaks from the guy it
        /// went through to the next guy behind, or into the enemy hero, and `landing`
        /// (that hit) plays as it arrives. "OVERKILL" pops on the first hop only;
        /// later hops wait `delay` so the chain reads front → back → hero.</summary>
        void Spill(OverkillSpilledEvent s, int laneIndex, float delay, GameEvent landing)
        {
            var through = _board.FindCardView(s.FromCardId);
            Vector3 from = through != null ? through.position : _board.LanePoint(laneIndex);
            var toView = s.ToCardId >= 0 ? _board.FindCardView(s.ToCardId) : null;
            Vector3 to = s.ToCardId < 0 ? _board.HeroPoint(s.ToPlayerId)
                       : toView != null ? toView.position : from;
            if (delay <= 0f) FloatAt(from + Vector3.up * 44f, "OVERKILL", OverkillColor, 24);

            var orb = _board.SpawnFxOrb(from, OverkillColor, new Color(1f, 0.35f, 0.15f, 0.8f));
            if (orb != null) orb.gameObject.SetActive(delay <= 0f);
            float total = delay + SpillTime;
            bool landed = false;
            Parallel(total, t =>
            {
                float k = Mathf.Clamp01((t * total - delay) / SpillTime);
                if (orb != null && k > 0f)
                {
                    orb.gameObject.SetActive(true);
                    float e = EaseIn(k);
                    orb.position = Vector3.Lerp(from, to, e) + Vector3.up * (50f * Mathf.Sin(e * Mathf.PI));
                    orb.localScale = Vector3.one * (1f + 0.4f * k);
                }
                if (t < 1f || landed) return;
                landed = true;
                if (orb != null) Destroy(orb.gameObject);
                if (landing != null) Instant(landing);
            });
        }

        static bool HasCombat(List<GameEvent> events)
        {
            foreach (var e in events)
                if (e is CardAttackedEvent || e is CardDiedEvent || e is PlayerDamagedEvent) return true;
            return false;
        }

        static string Signed(int n) => n >= 0 ? $"+{n}" : n.ToString();

        /// <summary>A red flash, a squash, and the number.</summary>
        void Hit(RectTransform view, int amount)
        {
            if (view == null) return;
            FloatAt(view.position, $"-{amount}", DamageColor, 34);
            var flash = _board.AddFlash(view, new Color(1f, 0.15f, 0.1f, 0.6f));
            Vector3 baseScale = view.localScale;
            Parallel(HitTime, t =>
            {
                if (view != null) view.localScale = baseScale * (1f - 0.08f * Mathf.Sin(t * Mathf.PI));
                if (flash != null)
                {
                    var c = flash.color;
                    c.a = 0.6f * (1f - t);
                    flash.color = c;
                    if (t >= 1f) Destroy(flash.gameObject);
                }
            });
        }

        /// <summary>Darkens, shrinks, tips over and fades. The redraw removes it for good.</summary>
        void Die(RectTransform view)
        {
            if (view == null) return;
            var group = view.GetComponent<CanvasGroup>();
            if (group == null) group = view.gameObject.AddComponent<CanvasGroup>();
            var shade = _board.AddFlash(view, new Color(0f, 0f, 0f, 0f));
            Vector3 baseScale = view.localScale;
            Vector3 home = view.localPosition;
            Parallel(DeathTime, t =>
            {
                if (view == null) return;
                float k = EaseIn(t);
                group.alpha = 1f - k;
                view.localScale = baseScale * (1f - 0.3f * k);
                view.localRotation = Quaternion.Euler(0f, 0f, -14f * k);
                view.localPosition = home + Vector3.down * (18f * k);
                if (shade != null) shade.color = new Color(0f, 0f, 0f, 0.55f * Mathf.Min(1f, t * 2f));
            });
        }

        /// <summary>Goldgen: the guy glints gold and bumps, a coin pops off it and arcs
        /// to its hero, and "+N g" rises there as it lands.</summary>
        IEnumerator GoldGen(RectTransform source, int playerId, int amount)
        {
            var flash = _board.AddFlash(source, new Color(1f, 0.82f, 0.3f, 0f));
            Vector3 baseScale = source.localScale;
            yield return Tween(GoldPulseTime, t =>
            {
                if (source != null) source.localScale = baseScale * (1f + 0.12f * Mathf.Sin(t * Mathf.PI));
                if (flash != null) flash.color = new Color(1f, 0.82f, 0.3f, 0.5f * Mathf.Sin(t * Mathf.PI));
                if (t >= 1f && flash != null) Destroy(flash.gameObject);
            });
            if (source == null) yield break;

            Vector3 from = source.position;
            Vector3 to = _board.HeroPoint(playerId);
            var coin = _board.SpawnFxCoin(from);
            bool landed = false;
            Parallel(CoinFlyTime, t =>
            {
                if (coin == null) return;
                float k = EaseInOut(t);
                coin.position = Vector3.Lerp(from, to, k) + Vector3.up * (90f * Mathf.Sin(k * Mathf.PI));
                coin.localScale = Vector3.one * (1f + 0.35f * Mathf.Sin(k * Mathf.PI));
                coin.localRotation = Quaternion.Euler(0f, 0f, 360f * k);
                if (t >= 1f && !landed)
                {
                    landed = true;
                    Destroy(coin.gameObject);
                    FloatAt(to + Vector3.down * 30f, $"+{amount}g", GoldColor, 28);
                }
            });
            yield return Wait(GoldStagger);
        }

        /// <summary>Any spell, for both players: it flies out of the caster's hand to
        /// the side of the board, big enough to read; a line shoots from it to its
        /// target (a guy or a hero), which gets ringed; a beat later it all fades as
        /// the spell's effects land.</summary>
        IEnumerator RevealSpell(SpellCastEvent sc)
        {
            Vector3 from = _board.HandPoint(sc.PlayerId);
            Vector3 to = _board.ScreenPoint(SpellRevealSpot);
            var card = _board.SpawnFxCard(sc.DefinitionId, sc.PlayerId, from, SpellRevealScale * 0.4f);
            if (card == null) yield break;
            var group = card.GetComponent<CanvasGroup>();

            yield return Tween(SpellFlyTime, t =>
            {
                if (card == null) return;
                float k = EaseOut(t);
                card.position = Vector3.Lerp(from, to, k);
                card.localScale = Vector3.one * Mathf.Lerp(SpellRevealScale * 0.4f, SpellRevealScale, k);
            });

            RectTransform target =
                sc.TargetCardInstanceId >= 0 ? _board.FindCardView(sc.TargetCardInstanceId) :
                sc.TargetPlayerId >= 0 ? _board.HeroPortrait(sc.TargetPlayerId) : null;
            RectTransform line = null;
            GameObject ring = null;
            if (target != null && card != null)
            {
                line = _board.SpawnFxLine(card.position, target.position, SpellTargetColor, 5f);
                line.SetAsFirstSibling();   // under the card
                ring = _board.AddTargetRing(target, SpellTargetColor);
                _rings.Add(ring);
                float length = line.sizeDelta.x;
                yield return Tween(SpellAimTime, t =>
                {
                    if (line != null) line.sizeDelta = new Vector2(length * EaseOut(t), line.sizeDelta.y);
                });
            }

            yield return Wait(SpellHoldTime);
            var lineGroup = line != null ? line.GetComponent<CanvasGroup>() : null;
            var ringGroup = ring != null ? ring.GetComponent<CanvasGroup>() : null;
            Parallel(0.3f, t =>
            {
                if (group != null) group.alpha = 1f - t;
                if (lineGroup != null) lineGroup.alpha = 1f - t;
                if (ringGroup != null) ringGroup.alpha = 1f - t;
                if (t < 1f) return;
                if (card != null) Destroy(card.gameObject);
                if (line != null) Destroy(line.gameObject);
                if (ring != null) { _rings.Remove(ring); Destroy(ring); }
            });
        }

        // ------------------------------------------------------------------
        // Phase 3: the new board
        // ------------------------------------------------------------------

        IEnumerator PlayOnNewBoard(List<GameEvent> events, Dictionary<int, RectTransform> leaving,
                                   Dictionary<int, Vector3> movedFrom)
        {
            int viewer = _board.ViewerId;

            // Hide everything that's about to arrive, so it can fly in on cue.
            var hidden = new Dictionary<int, (CanvasGroup group, float alpha)>();
            void Hide(int id)
            {
                var view = _board.FindCardView(id);
                if (view == null || hidden.ContainsKey(id)) return;
                var group = view.GetComponent<CanvasGroup>();
                if (group == null) group = view.gameObject.AddComponent<CanvasGroup>();
                hidden[id] = (group, group.alpha);
                group.alpha = 0f;
            }

            int opponentDraws = 0;
            foreach (var e in events)
            {
                switch (e)
                {
                    case CardDrawnEvent d: if (d.PlayerId == viewer) Hide(d.CardInstanceId); else opponentDraws++; break;
                    case CardConjuredEvent c: if (c.PlayerId == viewer) Hide(c.CardInstanceId); else opponentDraws++; break;
                    case CardTutoredEvent t: if (t.PlayerId == viewer) Hide(t.CardInstanceId); else opponentDraws++; break;
                    case CardPlayedEvent p: Hide(p.CardInstanceId); break;
                    case CardPlacedOnBoardEvent pl: Hide(pl.CardInstanceId); break;
                }
            }

            // Guys that moved wait where they stood (in plain sight) until their turn
            // to slide. One that died on arrival has no view here, so it's skipped: it
            // already faded out on the old board, where it was last seen.
            var moving = new Dictionary<int, (RectTransform view, Vector3 home)>();
            foreach (var from in movedFrom)
            {
                var view = _board.FindCardView(from.Key);
                if (view == null || hidden.ContainsKey(from.Key)) continue;
                moving[from.Key] = (view, view.localPosition);
                view.position = from.Value;
            }

            // The opponent's newest cards are the right-most backs.
            var backs = _board.OpponentHandBacks();
            var arrivingBacks = new Queue<RectTransform>();
            for (int i = Mathf.Max(0, backs.Count - opponentDraws); i < backs.Count; i++)
            {
                SetBackVisible(backs[i], false);
                arrivingBacks.Enqueue(backs[i]);
            }

            foreach (var e in events)
            {
                switch (e)
                {
                    case CardPutOnTopOfDeckEvent t:
                        yield return ToDeck(leaving, t.CardInstanceId, t.PlayerId, "TOP", TopColor);
                        break;
                    case CardPutOnBottomOfDeckEvent b:
                        yield return ToDeck(leaving, b.CardInstanceId, b.PlayerId, "BOTTOM", BottomColor);
                        break;
                    case CardDiscardedEvent d:
                        yield return Discard(leaving, d.CardInstanceId, d.PlayerId);
                        break;

                    case CardPlayedEvent p:
                        if (hidden.TryGetValue(p.CardInstanceId, out var played))
                        {
                            hidden.Remove(p.CardInstanceId);
                            if (p.PlayerId == viewer) Pop(played.group, played.alpha);
                            else yield return FlyIn(played.group, played.alpha, _board.HandPoint(p.PlayerId), OpponentPlayFlyTime, 0.5f);
                        }
                        break;

                    case CardMovedEvent m:
                        if (moving.TryGetValue(m.CardInstanceId, out var mover))
                        {
                            moving.Remove(m.CardInstanceId);
                            yield return WaitForParallel();   // the played guy it reacts to lands first
                            yield return Slide(mover.view, mover.home);
                        }
                        break;

                    case CardDrawnEvent d:
                        yield return Arrive(d.PlayerId, d.CardInstanceId, _board.DeckPoint(d.PlayerId), hidden, arrivingBacks);
                        break;
                    case CardTutoredEvent t:
                        // The opponent's search is announced; the card arrives like a draw.
                        if (t.PlayerId != viewer)
                            FloatAt(_board.DeckPoint(t.PlayerId) + Vector3.up * 60f, "TUTORED A CARD", TutorColor, 22);
                        yield return Arrive(t.PlayerId, t.CardInstanceId, _board.DeckPoint(t.PlayerId), hidden, arrivingBacks);
                        break;
                    case CardConjuredEvent c:
                        yield return Arrive(c.PlayerId, c.CardInstanceId, _board.ScreenPoint(new Vector2(0.5f, 0.5f)), hidden, arrivingBacks);
                        break;

                    case CardAddedToDeckEvent a:
                        yield return ShuffledIn(a.PlayerId);
                        break;

                    case CardPlacedOnBoardEvent pl:
                        // Dropped onto the slot from mid-board: Rubble Master's Clutter, or a
                        // summon filling several lanes, whose guys fan out overlapping.
                        if (hidden.TryGetValue(pl.CardInstanceId, out var placed))
                        {
                            hidden.Remove(pl.CardInstanceId);
                            StartCoroutine(FlyIn(placed.group, placed.alpha, _board.ScreenPoint(new Vector2(0.5f, 0.5f)),
                                                 OpponentPlayFlyTime, 0.5f));
                            _parallelUntil = Mathf.Max(_parallelUntil, Time.unscaledTime + OpponentPlayFlyTime / Speed);
                            yield return Wait(PlacedStagger);
                        }
                        break;
                }
            }

            // Anything still hidden (its event was skipped) comes back as it was.
            foreach (var h in hidden.Values)
                if (h.group != null) h.group.alpha = h.alpha;
            while (arrivingBacks.Count > 0) SetBackVisible(arrivingBacks.Dequeue(), true);
        }

        /// <summary>A card into a hand: your own flies from `from` to its place in
        /// the fan; the opponent's arrives as a back.</summary>
        IEnumerator Arrive(int playerId, int instanceId, Vector3 from,
                           Dictionary<int, (CanvasGroup group, float alpha)> hidden, Queue<RectTransform> arrivingBacks)
        {
            if (playerId == _board.ViewerId)
            {
                if (!hidden.TryGetValue(instanceId, out var card)) yield break;
                hidden.Remove(instanceId);
                StartCoroutine(FlyIn(card.group, card.alpha, from, DrawFlyTime, 0.55f));
                _parallelUntil = Mathf.Max(_parallelUntil, Time.unscaledTime + DrawFlyTime / Speed);
                yield return Wait(DrawStagger);
                yield break;
            }

            if (arrivingBacks.Count == 0) yield break;
            var back = arrivingBacks.Dequeue();
            if (back == null) yield break;
            var flyer = _board.SpawnFxBack(from, BoardView.DeckBackScale);
            Vector3 to = back.position;
            Quaternion toRotation = back.rotation;
            Parallel(DrawFlyTime, t =>
            {
                if (flyer == null) return;
                float k = EaseOut(t);
                flyer.position = Vector3.Lerp(from, to, k);
                flyer.rotation = Quaternion.Slerp(Quaternion.identity, toRotation, k);
                flyer.localScale = Vector3.one * Mathf.Lerp(BoardView.DeckBackScale, BoardView.OpponentBackScale, k);
                if (t >= 1f)
                {
                    Destroy(flyer.gameObject);
                    SetBackVisible(back, true);
                }
            });
            yield return Wait(DrawStagger);
        }

        /// <summary>A view already in its final spot slides in from `from`, growing from `startScale` of its size.</summary>
        IEnumerator FlyIn(CanvasGroup group, float alpha, Vector3 from, float duration, float startScale)
        {
            if (group == null) yield break;
            var rect = (RectTransform)group.transform;
            Vector3 home = rect.localPosition;
            Vector3 start = rect.parent.InverseTransformPoint(from);
            Vector3 baseScale = rect.localScale;
            group.alpha = alpha;
            yield return Tween(duration, t =>
            {
                if (rect == null) return;
                float k = EaseOut(t);
                rect.localPosition = Vector3.Lerp(start, home, k);
                rect.localScale = baseScale * Mathf.Lerp(startScale, 1f, k);
            });
        }

        /// <summary>A guy that changed slots, waiting where it used to stand, slides to its new one.</summary>
        IEnumerator Slide(RectTransform view, Vector3 home)
        {
            if (view == null) yield break;
            Vector3 start = view.localPosition;
            yield return Tween(MoveSlideTime, t =>
            {
                if (view != null) view.localPosition = Vector3.Lerp(start, home, EaseInOut(t));
            });
        }

        /// <summary>Your own play: drops into the slot with a little overshoot.</summary>
        void Pop(CanvasGroup group, float alpha)
        {
            if (group == null) return;
            var rect = (RectTransform)group.transform;
            Vector3 baseScale = rect.localScale;
            Parallel(PlayPopTime, t =>
            {
                if (rect == null) return;
                group.alpha = alpha * Mathf.Min(1f, t * 2.5f);
                rect.localScale = baseScale * Mathf.Lerp(1.25f, 1f, EaseOut(t));
            });
        }

        /// <summary>A card from a hand to a deck pile, shrinking to deck size, with a
        /// TOP / BOTTOM tag so it's clear which end it went to.</summary>
        IEnumerator ToDeck(Dictionary<int, RectTransform> leaving, int instanceId, int playerId, string tag, Color tagColor)
        {
            if (!leaving.TryGetValue(instanceId, out var ghost) || ghost == null) yield break;
            leaving.Remove(instanceId);
            var group = ghost.GetComponent<CanvasGroup>();
            if (group != null) group.alpha = 1f;

            Vector3 from = ghost.position;
            Vector3 to = _board.DeckPoint(playerId);
            Quaternion fromRotation = ghost.rotation;
            Vector3 fromScale = ghost.localScale;
            Vector3 toScale = Vector3.one * BoardView.DeckBackScale;
            bool bottom = tag == "BOTTOM";

            yield return Tween(ToDeckTime, t =>
            {
                if (ghost == null) return;
                float k = EaseInOut(t);
                // A small arc, so it reads as being placed rather than sliding.
                ghost.position = Vector3.Lerp(from, to, k) + Vector3.up * (60f * Mathf.Sin(k * Mathf.PI));
                ghost.rotation = Quaternion.Slerp(fromRotation, Quaternion.identity, k);
                ghost.localScale = Vector3.Lerp(fromScale, toScale, k);
                // Bottom: it tucks under the stack (fades as it arrives); top: it lands on it.
                if (group != null) group.alpha = bottom ? 1f - Mathf.Clamp01((t - 0.6f) / 0.4f) : 1f;
            });
            if (ghost != null) Destroy(ghost.gameObject);
            FloatAt(to + Vector3.up * 40f, tag, tagColor, 22);
            BumpDeck(playerId);
        }

        /// <summary>A discarded card lifts, reddens and fades away.</summary>
        IEnumerator Discard(Dictionary<int, RectTransform> leaving, int instanceId, int playerId)
        {
            if (!leaving.TryGetValue(instanceId, out var ghost) || ghost == null) yield break;
            leaving.Remove(instanceId);
            var group = ghost.GetComponent<CanvasGroup>();
            var flash = _board.AddFlash(ghost, new Color(0.9f, 0.1f, 0.1f, 0f));
            Vector3 from = ghost.position;
            Vector3 baseScale = ghost.localScale;
            FloatAt(from + Vector3.up * 70f, "DISCARD", DamageColor, 24);

            yield return Tween(DiscardTime, t =>
            {
                if (ghost == null) return;
                ghost.position = from + Vector3.up * (50f * EaseOut(t));
                ghost.localScale = baseScale * (1f - 0.25f * t);
                if (group != null) group.alpha = 1f - EaseIn(t);
                if (flash != null) flash.color = new Color(0.9f, 0.1f, 0.1f, 0.5f * Mathf.Min(1f, t * 3f));
            });
            if (ghost != null) Destroy(ghost.gameObject);
        }

        /// <summary>A fresh card (Clutter...) dropping onto a deck from mid-board.</summary>
        IEnumerator ShuffledIn(int playerId)
        {
            Vector3 from = _board.ScreenPoint(new Vector2(0.5f, 0.5f));
            Vector3 to = _board.DeckPoint(playerId);
            var flyer = _board.SpawnFxBack(from, BoardView.HandCardScale * 0.8f);
            yield return Tween(ToDeckTime, t =>
            {
                if (flyer == null) return;
                float k = EaseInOut(t);
                flyer.position = Vector3.Lerp(from, to, k) + Vector3.up * (80f * Mathf.Sin(k * Mathf.PI));
                flyer.localScale = Vector3.one * Mathf.Lerp(BoardView.HandCardScale * 0.8f, BoardView.DeckBackScale, k);
            });
            if (flyer != null) Destroy(flyer.gameObject);
            FloatAt(to + Vector3.up * 40f, "+1", DamageColor, 22);
            BumpDeck(playerId);
        }

        void BumpDeck(int playerId)
        {
            var pile = _board.DeckPile(playerId);
            if (pile == null) return;
            Parallel(0.2f, t =>
            {
                if (pile != null) pile.localScale = Vector3.one * (1f + 0.1f * Mathf.Sin(t * Mathf.PI));
            });
        }

        // ------------------------------------------------------------------
        // helpers
        // ------------------------------------------------------------------

        /// <summary>Before the redraw: a hand card about to leave. Your own is lifted
        /// as it is (face up); the opponent's is a back from the middle of their hand,
        /// shown when its turn comes.</summary>
        RectTransform Lift(int playerId, int instanceId)
        {
            if (_board.IsInHandView(instanceId))
            {
                var stolen = _board.StealCardView(instanceId);
                if (stolen != null) return stolen;
            }
            var back = _board.SpawnFxBack(_board.HandPoint(playerId), BoardView.OpponentBackScale);
            var group = back.GetComponent<CanvasGroup>();
            if (group != null) group.alpha = 0f;
            return back;
        }

        static void SetBackVisible(RectTransform back, bool visible)
        {
            if (back == null) return;
            var image = back.GetComponent<Image>();
            if (image != null) image.enabled = visible;
        }

        void FloatOnCard(int instanceId, string text, Color color, float lift = 0f)
        {
            var view = _board.FindCardView(instanceId);
            if (view != null) FloatAt(view.position + Vector3.up * lift, text, color, 30);
        }

        /// <summary>A number/word that rises and fades by itself.</summary>
        void FloatAt(Vector3 worldPos, string text, Color color, int size)
        {
            var label = _board.SpawnFxText(text, color, size, worldPos);
            var rect = (RectTransform)label.transform;
            Vector3 start = rect.localPosition;
            // Not counted as a parallel tween: the next step needn't wait for a number to fade.
            StartCoroutine(Tween(FloatTextTime, t =>
            {
                if (label == null) return;
                rect.localPosition = start + Vector3.up * (FloatTextRise * EaseOut(t));
                var c = color;
                c.a = 1f - Mathf.Clamp01((t - 0.55f) / 0.45f);
                label.color = c;
                if (t >= 1f) Destroy(label.gameObject);
            }, scaled: false));
        }

        /// <summary>Fire-and-forget tween; the batch still waits for it before the
        /// next phase (WaitForParallel), so a redraw never cuts one off.</summary>
        void Parallel(float duration, Action<float> step)
        {
            _parallelUntil = Mathf.Max(_parallelUntil, Time.unscaledTime + duration / Speed);
            StartCoroutine(Tween(duration, step));
        }

        IEnumerator WaitForParallel()
        {
            while (Time.unscaledTime < _parallelUntil) yield return null;
        }

        IEnumerator Tween(float duration, Action<float> step, bool scaled = true)
        {
            if (scaled) duration /= Speed;
            for (float t = 0f; t < duration; t += Time.unscaledDeltaTime)
            {
                step(t / duration);
                yield return null;
            }
            step(1f);
        }

        object Wait(float seconds) => new WaitForSecondsRealtime(seconds / Speed);

        static float EaseOut(float t) => 1f - (1f - t) * (1f - t);
        static float EaseIn(float t) => t * t;
        static float EaseInOut(float t) => t < 0.5f ? 2f * t * t : 1f - 2f * (1f - t) * (1f - t);
    }
}
