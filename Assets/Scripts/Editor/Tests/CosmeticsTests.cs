using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Client;
using Game.Client.View;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Heroes;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// What players equip (card arts, hero skins), how it gets into a match, and
    /// the Collection's filters. Nothing here calls CosmeticLoadout.Load or Save:
    /// those are the real saved picks of whoever runs the tests.
    /// </summary>
    public class CosmeticsTests
    {
        private const string Card = "test_card";
        private readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void CleanUp()
        {
            foreach (var thing in _made) Object.DestroyImmediate(thing);
            _made.Clear();
            HeroRuntime.Configure(null);
            AbilityRuntime.Configure(null);
        }

        // ---------- helpers ----------

        private T Make<T>() where T : ScriptableObject
        {
            var made = ScriptableObject.CreateInstance<T>();
            _made.Add(made);
            return made;
        }

        private CardArt Art(string artId, string hero = null)
        {
            var art = Make<CardArt>();
            art.ArtId = artId;
            art.CardId = Card;
            art.HeroId = hero;
            return art;
        }

        /// <summary>One card with a normal art, two alternates, and the Berserker's own version.</summary>
        private CardSkinLibrary Library()
        {
            var layout = Make<CardLayout>();
            layout.LayoutId = "default";
            var library = new CardSkinLibrary();
            library.Use(new[] { Art("base"), Art("alt"), Art("winter"), Art("rend", hero: "berserker") },
                        new CardBorder[0], new[] { layout });
            return library;
        }

        private static string Shown(CosmeticLoadout loadout, string heroId, CardSkinLibrary library) =>
            loadout.ArtFor(Card, heroId, library)?.ArtId;

        /// <summary>The art a copy shows in a match its owner entered with this look.</summary>
        private static string InMatch(PlayerLook look, string heroId, CardSkinLibrary library, CardDefinition def,
                                      string artOnTheCopy = null)
        {
            library.HeroOfPlayer = _ => heroId;
            library.ArtOfPlayer = (_, cardId) => look.ArtFor(cardId);
            return library.Resolve(def, CardFactory.Create(new GameState(seed: 1), def, 0, artOnTheCopy)).Art.ArtId;
        }

        private GuyCardDefinition Guy(string id = Card, string name = "Test Guy", int cost = 1)
        {
            var def = Make<GuyCardDefinition>();
            def.CardId = id;
            def.DisplayName = name;
            def.EnergyCost = cost;
            def.BaseAttack = 2;
            def.BaseHealth = 3;
            return def;
        }

        private SpellCardDefinition Spell(string id, string name, int cost = 1)
        {
            var def = Make<SpellCardDefinition>();
            def.CardId = id;
            def.DisplayName = name;
            def.EnergyCost = cost;
            return def;
        }

        // ---------- which art a card shows ----------

        [Test]
        public void NothingPicked_ShowsTheHerosVersion_OrTheNormalArt()
        {
            var library = Library();
            var loadout = new CosmeticLoadout();

            Assert.AreEqual("rend", Shown(loadout, "berserker", library));
            Assert.AreEqual("base", Shown(loadout, "thief", library));
            Assert.AreEqual("base", Shown(loadout, null, library));
        }

        [Test]
        public void PickForAllHeroes_LosesOnlyToAHerosOwnVersion()
        {
            var library = Library();
            var loadout = new CosmeticLoadout();
            loadout.PickArt(Card, null, "alt");

            Assert.AreEqual("alt", Shown(loadout, "thief", library));
            Assert.AreEqual("alt", Shown(loadout, null, library));
            Assert.AreEqual("rend", Shown(loadout, "berserker", library));
        }

        [Test]
        public void PickForOneHero_BeatsEverything_ForThatHeroOnly()
        {
            var library = Library();
            var loadout = new CosmeticLoadout();
            loadout.PickArt(Card, null, "alt");
            loadout.PickArt(Card, "berserker", "winter");

            Assert.AreEqual("winter", Shown(loadout, "berserker", library));
            Assert.AreEqual("alt", Shown(loadout, "thief", library));
        }

        [Test]
        public void PickingBaseForAHero_TurnsTheirVersionOff()
        {
            var library = Library();
            var loadout = new CosmeticLoadout();
            loadout.PickArt(Card, "berserker", "base");

            Assert.AreEqual("base", Shown(loadout, "berserker", library));
        }

        [Test]
        public void AnotherHerosVersion_IsNeverWorn()
        {
            var library = Library();
            var loadout = new CosmeticLoadout();
            loadout.PickArt(Card, "thief", "rend");
            loadout.PickArt(Card, null, "rend");

            Assert.AreEqual("base", Shown(loadout, "thief", library));
            Assert.AreEqual("base", Shown(loadout, null, library));
            Assert.AreEqual("rend", Shown(loadout, "berserker", library));
        }

        [Test]
        public void APickThatNoLongerExists_FallsToTheNextLevel()
        {
            var library = Library();
            var loadout = new CosmeticLoadout();
            loadout.PickArt(Card, "thief", "gone");
            loadout.PickArt(Card, "berserker", "gone");
            Assert.AreEqual("base", Shown(loadout, "thief", library));

            loadout.PickArt(Card, null, "alt");
            Assert.AreEqual("alt", Shown(loadout, "thief", library));
            Assert.AreEqual("rend", Shown(loadout, "berserker", library));

            loadout.PickArt(Card, null, "gone too");
            Assert.AreEqual("base", Shown(loadout, "thief", library));
        }

        [Test]
        public void ClearingAPick_GoesBackToTheLevelBelow()
        {
            var library = Library();
            var loadout = new CosmeticLoadout();
            loadout.PickArt(Card, null, "alt");
            loadout.PickArt(Card, "thief", "winter");

            loadout.PickArt(Card, "thief", null);
            Assert.IsNull(loadout.PickedArt(Card, "thief"));
            Assert.AreEqual("alt", Shown(loadout, "thief", library));

            loadout.PickArt(Card, null, null);
            Assert.IsNull(loadout.PickedArt(Card, null));
            Assert.AreEqual("base", Shown(loadout, "thief", library));
            Assert.DoesNotThrow(() => loadout.PickArt(Card, "king", null), "nothing to clear");
        }

        [Test]
        public void ACardWithNoArts_ShowsNone()
        {
            var loadout = new CosmeticLoadout();
            loadout.PickArt("unknown", null, "alt");
            Assert.IsNull(loadout.ArtFor("unknown", "thief", Library()));
            Assert.IsEmpty(loadout.LookFor("thief", Library()).CardArts);
        }

        [Test]
        public void EquippedArt_BeatsTheArtOnTheCopy_AndABadOneIsPassedOverQuietly()
        {
            var library = Library();
            var def = Guy();

            Assert.AreEqual("alt", InMatch(new PlayerLook { CardArts = { [Card] = "alt" } }, "thief", library, def, "winter"));
            foreach (string bad in new[] { "gone", "rend", "", null })
                Assert.AreEqual("winter", InMatch(new PlayerLook { CardArts = { [Card] = bad } }, "thief", library, def, "winter"),
                                $"equipped '{bad}'");
            // The other player may just have a newer picture: not worth a warning.
            UnityEngine.TestTools.LogAssert.NoUnexpectedReceived();
        }

        // ---------- the look that goes into a match ----------

        [Test]
        public void LookFor_ListsPicksThatAreWorn_AndNothingElse()
        {
            var library = Library();
            var loadout = new CosmeticLoadout();
            loadout.PickSkin("berserker", "frost");
            Assert.IsEmpty(loadout.LookFor("berserker", library).CardArts, "nothing picked");
            Assert.AreEqual("frost", loadout.LookFor("berserker", library).HeroSkinId);
            Assert.IsNull(loadout.LookFor("thief", library).HeroSkinId);

            loadout.PickArt(Card, null, "alt");
            Assert.AreEqual("alt", loadout.LookFor("thief", library).ArtFor(Card));
            Assert.IsEmpty(loadout.LookFor("berserker", library).CardArts, "Rend covers the pick for all heroes");

            loadout.PickArt(Card, "berserker", "base");
            Assert.AreEqual("base", loadout.LookFor("berserker", library).ArtFor(Card), "turning Rend off has to be said");
            Assert.AreEqual("alt", loadout.LookFor("thief", library).ArtFor(Card), "another hero's pick stays out of it");

            loadout.PickArt(Card, null, "gone");
            Assert.IsEmpty(loadout.LookFor("thief", library).CardArts, "that art is gone");
        }

        [Test]
        public void PickingTheNormalArt_StillBeatsAnArtSetOnOneCopy()
        {
            var library = Library();
            var def = Guy();
            var loadout = new CosmeticLoadout();
            Assert.AreEqual("winter", InMatch(loadout.LookFor("thief", library), "thief", library, def, "winter"));

            loadout.PickArt(Card, null, "base");
            var look = loadout.LookFor("thief", library);
            Assert.AreEqual("base", look.ArtFor(Card));
            Assert.AreEqual("base", InMatch(look, "thief", library, def, "winter"));
        }

        [Test]
        public void LookFor_InAMatch_ShowsExactlyWhatTheCollectionSaid()
        {
            var library = Library();
            var def = Guy();
            var picks = new[] { null, "base", "alt", "rend", "gone" };

            foreach (string hero in new[] { "berserker", "thief" })
                foreach (string forAll in picks)
                    foreach (string forHero in picks)
                    {
                        var loadout = new CosmeticLoadout();
                        loadout.PickArt(Card, null, forAll);
                        loadout.PickArt(Card, hero, forHero);
                        Assert.AreEqual(Shown(loadout, hero, library),
                                        InMatch(loadout.LookFor(hero, library), hero, library, def),
                                        $"{hero}, all: {forAll ?? "-"}, hero: {forHero ?? "-"}");
                    }
        }

        [Test]
        public void StartGame_PutsEachLookOnItsPlayer_AsACopy()
        {
            var mine = new PlayerLook { HeroSkinId = "frost", CardArts = { [Card] = "alt" } };
            var theirs = new PlayerLook { CardArts = { [Card] = "winter" } };
            var state = new GameState(seed: 1);
            CommandResolver.Resolve(state, new StartGameCommand(1, Looks: new[] { mine, theirs }));

            Assert.AreEqual("frost", state.Players[0].Look.HeroSkinId);
            Assert.AreEqual("alt", state.Players[0].Look.ArtFor(Card));
            Assert.IsNull(state.Players[1].Look.HeroSkinId);
            Assert.AreEqual("winter", state.Players[1].Look.ArtFor(Card));

            mine.CardArts[Card] = "changed later";
            Assert.AreEqual("alt", state.Players[0].Look.ArtFor(Card));
        }

        [Test]
        public void StartGame_WithLooksMissing_GivesEmptyOnes()
        {
            foreach (var looks in new[] { null, new PlayerLook[0], new PlayerLook[] { null, null } })
            {
                var state = new GameState(seed: 1);
                CommandResolver.Resolve(state, new StartGameCommand(1, Looks: looks));
                foreach (var player in state.Players)
                {
                    Assert.IsNotNull(player.Look);
                    Assert.IsNull(player.Look.HeroSkinId);
                    Assert.IsEmpty(player.Look.CardArts);
                }
            }
        }

        [Test]
        public void Clean_DropsBlankAndOverlongIds()
        {
            string longest = new string('x', PlayerLook.MaxIdLength), tooLong = longest + "x";
            var clean = PlayerLook.Clean(new PlayerLook
            {
                HeroSkinId = longest,
                CardArts =
                {
                    ["fine"] = "alt", [longest] = longest,
                    [tooLong] = "alt", ["long art"] = tooLong, [" "] = "alt", ["blank"] = " ", ["null"] = null,
                },
            });

            Assert.AreEqual(longest, clean.HeroSkinId);
            CollectionAssert.AreEquivalent(new[] { "fine", longest }, clean.CardArts.Keys);
            Assert.IsNull(PlayerLook.Clean(new PlayerLook { HeroSkinId = tooLong }).HeroSkinId);
            Assert.IsNull(PlayerLook.Clean(new PlayerLook { HeroSkinId = "  " }).HeroSkinId);
        }

        [Test]
        public void Clean_KeepsOnlySoMany_AndIsNeverNull()
        {
            var huge = new PlayerLook();
            for (int i = 0; i < PlayerLook.MaxCardArts + 50; i++) huge.CardArts["card" + i] = "alt";
            Assert.AreEqual(PlayerLook.MaxCardArts, PlayerLook.Clean(huge).CardArts.Count);

            Assert.IsEmpty(PlayerLook.Clean(null).CardArts);
            Assert.IsEmpty(PlayerLook.Clean(new PlayerLook { CardArts = null }).CardArts);
        }

        [Test]
        public void Preview_BelongsToNobody_AndShowsTheArtItWasAskedFor()
        {
            var library = Library();
            library.HeroOfPlayer = id => id == 0 ? "thief" : null;
            var def = Guy();
            var one = CardFactory.Preview(def, "rend");
            var two = CardFactory.Preview(def);

            Assert.AreEqual(-1, one.OwnerId);
            Assert.Less(one.InstanceId, 0);
            Assert.AreNotEqual(one.InstanceId, two.InstanceId);
            Assert.AreEqual(3, one.CurrentHealth);
            Assert.AreEqual("rend", library.Resolve(def, one).Art.ArtId);
            Assert.AreEqual("base", library.Resolve(def, two).Art.ArtId);
        }

        // ---------- saving ----------

        [Test]
        public void Loadout_SurvivesSavingAndLoading()
        {
            var loadout = new CosmeticLoadout { HeroId = "king" };
            loadout.PickArt(Card, null, "alt");
            loadout.PickArt(Card, "berserker", "base");
            loadout.PickSkin("berserker", "frost");
            var back = CosmeticLoadout.FromJson(loadout.ToJson());

            Assert.AreEqual("king", back.HeroId);
            Assert.AreEqual("alt", back.PickedArt(Card, null));
            Assert.AreEqual("base", back.PickedArt(Card, "berserker"));
            Assert.AreEqual("frost", back.SkinOf("berserker"));
            Assert.AreEqual(loadout.ToJson(), back.ToJson());

            back.PickSkin("berserker", null);
            Assert.IsNull(back.SkinOf("berserker"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("null")]
        [TestCase("not json")]
        [TestCase("[]")]
        [TestCase("{\"CardArts\":{\"a\":")]
        [TestCase("{\"CardArts\":5}")]
        [TestCase("{\"CardArts\":null,\"HeroCardArts\":null,\"HeroSkins\":null}")]
        [TestCase("{\"HeroCardArts\":{\"thief\":null}}")]
        public void ADamagedSave_StartsOverWithNothingEquipped(string json)
        {
            var library = Library();
            var loadout = CosmeticLoadout.FromJson(json);

            Assert.IsNull(loadout.HeroId);
            Assert.AreEqual("base", Shown(loadout, "thief", library));
            loadout.PickArt(Card, "thief", "alt");
            loadout.PickSkin("thief", "frost");
            Assert.AreEqual("alt", Shown(loadout, "thief", library));
            Assert.AreEqual("frost", loadout.LookFor("thief", library).HeroSkinId);
        }

        // ---------- heroes.json ----------

        [Test]
        public void HeroLoader_ReadsSummaryTagsAndSkins()
        {
            var hero = HeroLoader.Parse(@"{ ""heroes"": [ { ""heroId"": ""h"", ""displayName"": ""H"",
                ""archetypes"": [""Tank"", ""Mage""], ""summary"": ""Hits things."", ""tags"": [""slow"", "" "", ""big""],
                ""skins"": [ { ""skinId"": ""frost"", ""name"": ""Frosty"" }, { ""skinId"": ""plain"" },
                             { ""skinId"": ""base"", ""name"": ""No"" }, { ""skinId"": "" "", ""name"": ""No"" },
                             { ""name"": ""No"" } ] } ] }").Get("h");

            Assert.AreEqual("Hits things.", hero.Summary);
            CollectionAssert.AreEqual(new[] { "slow", "big" }, hero.Tags);
            CollectionAssert.AreEqual(new[] { "frost", "plain" }, hero.Skins.Select(s => s.SkinId).ToList());
            CollectionAssert.AreEqual(new[] { "Frosty", "plain" }, hero.Skins.Select(s => s.Name).ToList());
        }

        [Test]
        public void HeroLoader_ManagesWithoutThem()
        {
            var hero = HeroLoader.Parse(
                @"{ ""heroes"": [ { ""heroId"": ""h"", ""displayName"": ""H"", ""archetypes"": [""Tank"", ""Mage""] } ] }").Get("h");

            Assert.AreEqual("", hero.Summary);
            Assert.IsEmpty(hero.Tags);
            Assert.IsEmpty(hero.Skins);
            Assert.IsEmpty(hero.BaseDeck);
        }

        // ---------- the Collection's filters ----------

        private GuyCardDefinition _knight;      // Tank, 3 energy, Common, "defend", tribe "human"
        private GuyCardDefinition _colossus;    // Tank or Mage, 9 energy, Epic, tag "giant"
        private SpellCardDefinition _bolt;      // Mage, 1 energy, Rare, gives "pierce"
        private GuyCardDefinition _token;       // no class, 1 energy, Common, a token
        private CardDefinition[] _all;

        private void MakeCards()
        {
            var abilities = new AbilityDatabase();
            abilities.Register(new AbilityDefinition { AbilityId = "defend", DisplayName = "Sturdy" });
            abilities.Register(new AbilityDefinition { AbilityId = "pierce", DisplayName = "Pierce" });
            AbilityRuntime.Configure(abilities);
            var heroes = new HeroDatabase();
            heroes.Register(new HeroDefinition { HeroId = "king", Archetypes = { Archetype.Tank, Archetype.Bruiser } });
            heroes.Register(new HeroDefinition { HeroId = "witch", Archetypes = { Archetype.Mage, Archetype.Healer } });
            HeroRuntime.Configure(heroes);

            _knight = Guy("knight", "Knight", cost: 3);
            _knight.Archetypes = new List<Archetype> { Archetype.Tank };
            _knight.Tribes = new List<string> { "human" };
            _knight.Abilities = new List<AbilityRef> { new AbilityRef { Id = "defend", X = 2 } };
            _colossus = Guy("colossus", "Colossus", cost: 9);
            _colossus.Archetypes = new List<Archetype> { Archetype.Tank, Archetype.Mage };
            _colossus.ArchetypeMatch = ArchetypeMatch.Any;
            _colossus.Rarity = Rarity.Epic;
            _colossus.Tags = new List<string> { "giant" };
            _bolt = Spell("bolt", "Bolt");
            _bolt.Archetypes = new List<Archetype> { Archetype.Mage };
            _bolt.Rarity = Rarity.Rare;
            _bolt.Description = "{name} deals 3 damage.";
            _bolt.GrantAbilityId = "pierce";
            _token = Guy("token", "Nobody");
            _token.Tags = new List<string> { CardDefinition.TokenTag };
            _all = new CardDefinition[] { _knight, _colossus, _bolt, _token };
        }

        private void Expect(CollectionFilter filter, params CardDefinition[] cards) =>
            CollectionAssert.AreEquivalent(cards.Select(c => c.CardId).ToList(),
                                           _all.Where(c => filter.Matches(c)).Select(c => c.CardId).ToList());

        [Test]
        public void Filter_EmptyLetsEverythingThrough_AndClearEmptiesIt()
        {
            MakeCards();
            var filter = new CollectionFilter();
            Assert.IsTrue(filter.IsEmpty);
            Expect(filter, _all);
            Assert.IsFalse(filter.Matches(null));

            var narrowings = new System.Action<CollectionFilter>[]
            {
                f => f.Search = "knight", f => f.HeroId = "king", f => f.Kind = CardKind.Guy,
                f => f.Classes.Add(Archetype.Tank), f => f.Costs.Add(3), f => f.Rarities.Add(Rarity.Epic),
                f => f.AbilityIds.Add("defend"), f => f.Tags.Add("human"),
            };
            foreach (var narrow in narrowings)
            {
                narrow(filter);
                Assert.IsFalse(filter.IsEmpty);
                filter.Clear();
                Assert.IsTrue(filter.IsEmpty);
            }
            foreach (var narrow in narrowings) narrow(filter);
            filter.Clear();
            Expect(filter, _all);
        }

        [Test]
        public void Filter_ByKindRarityAndClass()
        {
            MakeCards();
            Expect(new CollectionFilter { Kind = CardKind.Spell }, _bolt);
            Expect(new CollectionFilter { Kind = CardKind.Guy }, _knight, _colossus, _token);
            Expect(new CollectionFilter { Rarities = { Rarity.Epic } }, _colossus);
            Expect(new CollectionFilter { Rarities = { Rarity.Epic, Rarity.Rare } }, _colossus, _bolt);
            Expect(new CollectionFilter { Classes = { Archetype.Tank } }, _knight, _colossus);
            Expect(new CollectionFilter { Classes = { Archetype.Tank, Archetype.Mage } }, _knight, _colossus, _bolt);
            Expect(new CollectionFilter { Classes = { Archetype.Colorless } }, _token);
        }

        [Test]
        public void Filter_ByCost_TheTopOneMeansThatMuchOrMore()
        {
            MakeCards();
            Expect(new CollectionFilter { Costs = { 3 } }, _knight);
            Expect(new CollectionFilter { Costs = { 1, 3 } }, _knight, _bolt, _token);
            Expect(new CollectionFilter { Costs = { CollectionFilter.TopCost } }, _colossus);
            Expect(new CollectionFilter { Costs = { CollectionFilter.TopCost - 1 } });
        }

        [Test]
        public void Filter_ByAbilityAndByTagOrTribe()
        {
            MakeCards();
            Expect(new CollectionFilter { AbilityIds = { "defend" } }, _knight);
            Expect(new CollectionFilter { AbilityIds = { "pierce" } }, _bolt);
            Expect(new CollectionFilter { AbilityIds = { "defend", "pierce" } }, _knight, _bolt);
            Expect(new CollectionFilter { Tags = { "giant" } }, _colossus);
            Expect(new CollectionFilter { Tags = { "human" } }, _knight);
            Expect(new CollectionFilter { Tags = { "giant", "human" } }, _colossus, _knight);
        }

        [Test]
        public void Filter_ByHero_MeansWhatTheyCanBeOffered()
        {
            MakeCards();
            Expect(new CollectionFilter { HeroId = "king" }, _knight, _colossus);
            Expect(new CollectionFilter { HeroId = "witch" }, _colossus, _bolt);

            _knight.Heroes = new List<string> { "witch" };   // signed to a hero: the classes stop mattering
            Expect(new CollectionFilter { HeroId = "king" }, _colossus);
            Expect(new CollectionFilter { HeroId = "witch" }, _knight, _colossus, _bolt);
        }

        [Test]
        public void Filter_SearchReadsNamesRulesAbilitiesAndSkins()
        {
            MakeCards();
            Expect(new CollectionFilter { Search = " KNIG " }, _knight);
            Expect(new CollectionFilter { Search = "3 damage" }, _bolt);
            Expect(new CollectionFilter { Search = "bolt deals" }, _bolt);
            Expect(new CollectionFilter { Search = "sturdy" }, _knight);
            Expect(new CollectionFilter { Search = "zzz" });

            var filter = new CollectionFilter { Search = "rend" };
            Assert.IsFalse(filter.Matches(_bolt));
            Assert.IsTrue(filter.Matches(_bolt, new[] { null, "Rend" }));
        }

        [Test]
        public void Filters_AllHaveToAgree()
        {
            MakeCards();
            var filter = new CollectionFilter { HeroId = "king", Kind = CardKind.Guy, Classes = { Archetype.Tank } };
            Expect(filter, _knight, _colossus);
            filter.Rarities.Add(Rarity.Common);
            Expect(filter, _knight);
            filter.Search = "colossus";
            Expect(filter);
        }

        [Test]
        public void Collection_ListsTokensButNotTestCards()
        {
            MakeCards();
            Assert.IsTrue(CollectionFilter.IsListed(_knight));
            Assert.IsTrue(CollectionFilter.IsListed(_token), "tokens show up in matches");
            _knight.Tags = new List<string> { "test" };
            Assert.IsFalse(CollectionFilter.IsListed(_knight));
            Assert.IsFalse(CollectionFilter.IsListed(null));
        }
    }
}
