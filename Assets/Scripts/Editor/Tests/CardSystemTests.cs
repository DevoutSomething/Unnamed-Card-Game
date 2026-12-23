using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Cards.EditorTools;
using Game.Client.View;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    public class CardSystemTests
    {
        [SetUp]
        public void RegisterTestAbilities()
        {
            // Load the real vocabulary so tests exercise the shipped data too.
            AbilityRuntime.Configure(AbilityLoader.Parse(
                System.IO.File.ReadAllText("Assets/GameData/abilities.json")));
        }

        [TearDown]
        public void ResetAbilities()
        {
            AbilityRuntime.Configure(null);
            foreach (var card in _spawned) Object.DestroyImmediate(card);
            _spawned.Clear();
        }

        // ---------- helpers ----------

        private static GuyCardDefinition Guy(string id = "test_guy", int attack = 2, int health = 3,
                                             int cost = 1, int killGold = 5)
        {
            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = id;
            def.DisplayName = "Test Guy";
            def.EnergyCost = cost;
            def.BaseAttack = attack;
            def.BaseHealth = health;
            def.KillRewardGold = killGold;
            return def;
        }

        private static SpellCardDefinition Spell(string id = "test_spell", int cost = 2)
        {
            var def = ScriptableObject.CreateInstance<SpellCardDefinition>();
            def.CardId = id;
            def.DisplayName = "Test Spell";
            def.EnergyCost = cost;
            return def;
        }

        // ---------- CardFactory ----------

        [Test]
        public void TryCreate_SeedsGuyStatsFromDefinition()
        {
            var state = new GameState(seed: 1);

            bool ok = CardFactory.TryCreate(state, Guy(), ownerId: 0, out var card, out string error);

            Assert.IsTrue(ok, error);
            Assert.AreEqual("test_guy", card.DefinitionId);
            Assert.AreEqual(0, card.OwnerId);
            Assert.AreEqual(2, card.CurrentAttack);
            Assert.AreEqual(3, card.CurrentHealth);
            Assert.AreEqual(1, card.CurrentCost);
            Assert.AreEqual(5, card.KillRewardGold);
            Assert.IsNull(card.ArtId, "no artId given -> default art");
        }

        [Test]
        public void TryCreate_AllocatesUniqueInstanceIds()
        {
            var state = new GameState(seed: 1);
            var def = Guy();

            CardFactory.TryCreate(state, def, 0, out var a, out _);
            CardFactory.TryCreate(state, def, 1, out var b, out _);

            Assert.AreNotEqual(a.InstanceId, b.InstanceId);
        }

        [Test]
        public void TryCreate_SpellHasNoCombatStats()
        {
            var state = new GameState(seed: 1);

            bool ok = CardFactory.TryCreate(state, Spell(), 0, out var card, out string error);

            Assert.IsTrue(ok, error);
            Assert.AreEqual(0, card.CurrentAttack);
            Assert.AreEqual(0, card.CurrentHealth);
            Assert.AreEqual(2, card.CurrentCost);
        }

        [Test]
        public void TryCreate_RejectsBadInput()
        {
            var state = new GameState(seed: 1);

            Assert.IsFalse(CardFactory.TryCreate(state, null, 0, out _, out string e1));
            StringAssert.Contains("null", e1);

            Assert.IsFalse(CardFactory.TryCreate(state, Guy(), ownerId: 7, out _, out string e2));
            StringAssert.Contains("ownerId", e2);

            var blankId = Guy(id: "");
            Assert.IsFalse(CardFactory.TryCreate(state, blankId, 0, out _, out string e3));
            StringAssert.Contains("CardId", e3);
        }

        [Test]
        public void TryCreate_StoresRequestedArtId()
        {
            var state = new GameState(seed: 1);

            CardFactory.TryCreate(state, Guy(), 0, out var card, out _, artId: "holo");

            Assert.AreEqual("holo", card.ArtId);
        }

        // ---------- Abilities ----------

        [Test]
        public void TryCreate_DeepCopiesAbilitiesFromDefinition()
        {
            var state = new GameState(seed: 1);
            var def = Guy();
            def.Abilities.Add(new AbilityRef { Id = "defend", X = 2 });

            var card = CardFactory.Create(state, def, 0);

            Assert.AreEqual(1, card.Abilities.Count);
            Assert.AreEqual("defend", card.Abilities[0].Id);
            Assert.AreEqual(2, card.Abilities[0].X);

            card.Abilities[0].X = 99; // instance upgrade must not touch the asset
            Assert.AreEqual(2, def.Abilities[0].X);
        }

        [Test]
        public void Defend_ReducesCombatDamage()
        {
            var state = new GameState(seed: 1);
            var attacker = CardFactory.Create(state, Guy(attack: 3), 0);
            var defender = CardFactory.Create(state, Guy(health: 5), 1);
            defender.Abilities.Add(new AbilityRef { Id = "defend", X = 2 });

            MutationHelper.DealCombatDamage(defender, attacker, state.Rng, new List<GameEvent>());

            Assert.AreEqual(4, defender.CurrentHealth, "3 damage - 2 defend = 1");
        }

        [Test]
        public void Thorns_ReflectsDamageWithoutAwardingKillGold()
        {
            var state = new GameState(seed: 1);
            var attacker = CardFactory.Create(state, Guy(attack: 1, health: 2, killGold: 9), 0);
            var hedgehog = CardFactory.Create(state, Guy(health: 5), 1);
            hedgehog.Abilities.Add(new AbilityRef { Id = "thorns", X = 2 });

            MutationHelper.DealCombatDamage(hedgehog, attacker, state.Rng, new List<GameEvent>());

            Assert.AreEqual(4, hedgehog.CurrentHealth, "took the hit");
            Assert.AreEqual(0, attacker.CurrentHealth, "thorns killed the attacker");
            Assert.IsFalse(attacker.LastDamageWasCombatDamage, "thorns is direct damage -> no kill gold");
        }

        [Test]
        public void Bounty_GrantsGoldToKillersOwnerOnCombatKill()
        {
            var state = new GameState(seed: 1);
            int ownerStart = state.Players[0].Gold;
            var events = new List<GameEvent>();
            var killer = CardFactory.Create(state, Guy(attack: 5), 0);
            killer.Abilities.Add(new AbilityRef { Id = "bounty", X = 2 });
            var victim = CardFactory.Create(state, Guy(health: 1, killGold: 3), 1);

            CardZones.TryPlaceInLane(state, killer, 0, -1, events, out _);
            CardZones.TryPlaceInLane(state, victim, 0, -1, events, out _);
            CombatResolver.Resolve(state, events);

            // killRewardGold (3) + bounty (2)
            Assert.AreEqual(ownerStart + 5, state.Players[0].Gold);
        }

        // ---------- Card meta tags & skin validity ----------

        [Test]
        public void IsValidFor_EnforcesCardMetaTagsAndArtOwnership()
        {
            var card = Guy(id: "dragon_01");
            card.Tags.Add("dragon");

            var art = ScriptableObject.CreateInstance<CardArt>();
            art.ArtId = "base";
            art.CardId = "dragon_01";

            var border = ScriptableObject.CreateInstance<CardBorder>();
            border.BorderId = "dragon_frame";
            border.RequiredCardTags.Add("dragon");

            var skin = new CardSkin { Art = art, Border = border };
            Assert.IsTrue(skin.IsValidFor(card, out string error), error);

            card.Tags.Clear();
            Assert.IsFalse(skin.IsValidFor(card, out _), "border requires the 'dragon' meta tag");

            var foreignArt = ScriptableObject.CreateInstance<CardArt>();
            foreignArt.ArtId = "base";
            foreignArt.CardId = "someone_else";
            var stolen = new CardSkin { Art = foreignArt };
            Assert.IsFalse(stolen.IsValidFor(card, out _), "art belongs to a different card");
        }

        [Test]
        public void IsValidFor_PassesWithNoTagRequirements()
        {
            var card = Guy();
            var border = ScriptableObject.CreateInstance<CardBorder>();
            border.BorderId = "plain";

            var skin = new CardSkin { Border = border };
            Assert.IsTrue(skin.IsValidFor(card, out string error), error);
        }

        // ---------- Which art shows ----------

        private static readonly Sprite Picture = MakePicture(100, 100);
        private static readonly Sprite OtherPicture = MakePicture(100, 100);

        private static Sprite MakePicture(int width, int height) =>
            Sprite.Create(new Texture2D(width, height), new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f));

        private static CardArt Art(string artId, string hero = null, string name = null, string layout = null,
                                   CardPart hide = CardPart.None, bool painted = true, string cardId = "test_guy")
        {
            var art = ScriptableObject.CreateInstance<CardArt>();
            art.ArtId = artId;
            art.CardId = cardId;
            art.HeroId = hero;
            art.DisplayName = name;
            art.LayoutId = layout;
            art.Hide = hide;
            art.Image = painted ? (artId == CardArt.BaseId ? Picture : OtherPicture) : null;
            return art;
        }

        private static CardLayout Layout(string id)
        {
            var layout = ScriptableObject.CreateInstance<CardLayout>();
            layout.LayoutId = id;
            return layout;
        }

        /// <summary>A library holding exactly these arts. Player 0 is the Berserker,
        /// player 1 the Blood Mage.</summary>
        private static CardSkinLibrary Library(params CardArt[] arts)
        {
            var library = new CardSkinLibrary { HeroOfPlayer = id => id == 0 ? "berserker" : "bloodmage" };
            library.Use(arts, new CardBorder[0], new[] { Layout("default"), Layout("fullart") });
            return library;
        }

        private static CardInstance Copy(CardDefinition def, int owner = 0, string artId = null)
        {
            var card = CardFactory.Create(new GameState(seed: 1), def, owner);
            card.ArtId = artId;
            return card;
        }

        [Test]
        public void Art_BaseBeatsOtherArtsThatAreAlsoDefault()
        {
            // The importer marks every art Default, and used to hand back whichever
            // loaded first: adding "alt" would have replaced the normal art.
            var library = Library(Art("alt"), Art("base"), Art("winter"));

            Assert.AreEqual("base", library.Resolve(Guy()).Art.ArtId);
            Assert.AreEqual("base", library.Resolve(Guy(), Copy(Guy())).Art.ArtId);
        }

        [Test]
        public void Art_ACopyCanAskForAnotherArt_AndABadRequestGetsTheNormalOne()
        {
            var library = Library(Art("base"), Art("alt"));

            Assert.AreEqual("alt", library.Resolve(Guy(), Copy(Guy(), artId: "alt")).Art.ArtId);

            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning,
                new System.Text.RegularExpressions.Regex("no art 'gone'"));
            Assert.AreEqual("base", library.Resolve(Guy(), Copy(Guy(), artId: "gone")).Art.ArtId);
        }

        [Test]
        public void Art_HeroSkinFollowsTheOwnersHero_AndBeatsTheChosenArt()
        {
            var library = Library(Art("base"), Art("alt"), Art("berserker", hero: "berserker", name: "Rend"));
            var def = Guy();

            Assert.AreEqual("Rend", library.Resolve(def, Copy(def, owner: 0)).NameFor(def));
            Assert.AreEqual("Rend", library.Resolve(def, Copy(def, owner: 0, artId: "alt")).NameFor(def));
            Assert.AreEqual("Test Guy", library.Resolve(def, Copy(def, owner: 1)).NameFor(def), "another hero's skin");
            Assert.AreEqual("Test Guy", library.Resolve(def).NameFor(def), "no owner, no hero");
        }

        [Test]
        public void Art_WithNoPictureYet_BorrowsTheNormalOneButKeepsItsName()
        {
            var library = Library(Art("base"), Art("berserker", hero: "berserker", name: "Rend", layout: "fullart",
                                                   hide: CardPart.Cost, painted: false));
            var def = Guy();
            var skin = library.Resolve(def, Copy(def));

            Assert.AreSame(Picture, skin.Image);
            Assert.AreEqual("Rend", skin.NameFor(def));
            Assert.AreEqual("default", skin.Layout.LayoutId, "the normal picture, drawn the normal way");
            Assert.IsFalse(skin.Hides(CardPart.Cost), "nobody painted a cost into the normal picture");
        }

        [Test]
        public void Art_PicksItsLayout_AndAMissingLayoutFallsBack()
        {
            var library = Library(Art("base"), Art("full", layout: "fullart"), Art("typo", layout: "fulart"));

            Assert.AreEqual("default", library.Resolve(Guy()).Layout.LayoutId);
            Assert.AreEqual("fullart", library.Resolve(Guy(), Copy(Guy(), artId: "full")).Layout.LayoutId);

            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning,
                new System.Text.RegularExpressions.Regex("wants layout 'fulart'"));
            Assert.AreEqual("default", library.Resolve(Guy(), Copy(Guy(), artId: "typo")).Layout.LayoutId);
        }

        [Test]
        public void Resolve_NeverReturnsNull()
        {
            var library = Library();

            Assert.IsNotNull(library.Resolve(null));
            Assert.IsNotNull(library.Resolve(Guy()));
            Assert.IsNull(library.Resolve(Guy()).Image);
        }

        [Test]
        public void ShippedSkins_ZapIsRendForTheBerserkerOnly()
        {
            var file = JsonUtility.FromJson<CardPipeline.SkinsFile>(
                System.IO.File.ReadAllText("Assets/GameData/skins.json"));
            var rend = file.skins.Single(s => s.cardId == "zap_01" && s.hero == "berserker");

            Assert.AreEqual("Rend", rend.name);
            Assert.AreEqual(1, file.skins.Count(s => s.cardId == "zap_01" && s.name == "Rend"));
        }

        [Test]
        public void DevGive_CanDealACardInAParticularArt()
        {
            CardCatalogRuntime.Configure(new List<CardDefinition> { Guy() });
            try
            {
                var state = new GameState(seed: 1) { TestMode = true };
                CommandResolver.Resolve(state, new DevCommand(0, "give", 0, "test_guy:alt"));
                CommandResolver.Resolve(state, new DevCommand(0, "give", 0, "test_guy"));

                CollectionAssert.AreEqual(new[] { "alt", null },
                                          state.Players[0].cardsInHand.Select(c => c.ArtId).ToArray());
            }
            finally { CardCatalogRuntime.Configure(null); }
        }

        // ---------- What gets printed on the card ----------

        private readonly List<GameObject> _spawned = new();

        /// <summary>A real card of this layout, bound to these.</summary>
        private CardView Bind(CardDefinition def, CardInstance inst, CardArt art, bool inPlay = false,
                              string layout = "default")
        {
            var root = CardViewPrefabBuilder.BuildCard(layout);
            _spawned.Add(root);
            var view = root.GetComponent<CardView>();
            view.Bind(def, inst, new CardSkin { Art = art }, inPlay);
            return view;
        }

        private static bool Printed(UnityEngine.UI.Text label) => label.gameObject.activeInHierarchy && label.text != "";

        private const CardPart Everything = CardPart.Name | CardPart.Cost | CardPart.Rules | CardPart.Stats
                                            | CardPart.Frame;

        [Test]
        public void Card_PrintsEverythingByDefault([Values("default", "fullart", "fullcard")] string layout)
        {
            var def = Guy();
            def.Description = "{name} says hello.";
            def.Archetypes.Add(Archetype.Tank);
            var view = Bind(def, null, Art("base"), layout: layout);

            Assert.AreEqual("Test Guy", view.NameText.text);
            Assert.AreEqual("Test Guy says hello.", view.DescriptionText.text);
            Assert.AreEqual("1", view.CostText.text);
            Assert.AreEqual("2", view.AttackText.text);
            Assert.AreEqual("3", view.HealthText.text);
            Assert.AreEqual("BOUNTY 5", view.KillGoldText.text);
            Assert.IsTrue(new[] { view.NameText, view.DescriptionText, view.CostText, view.AttackText,
                                  view.HealthText, view.KillGoldText }.All(Printed));
            Assert.IsFalse(Printed(view.OriginalNameText), "it has its own name");
            Assert.IsFalse(Printed(view.SpellText), "it's not a spell");
        }

        [Test]
        public void Card_TextFreeArt_StillShowsAttackAndHealthInPlay(
            [Values("default", "fullart", "fullcard")] string layout)
        {
            var def = Guy();
            def.Description = "Words.";
            def.Archetypes.Add(Archetype.Mage);
            var art = Art("full", hide: Everything);

            var inHand = Bind(def, Copy(def), art, layout: layout);
            Assert.IsFalse(new[] { inHand.NameText, inHand.DescriptionText, inHand.CostText, inHand.AttackText,
                                   inHand.HealthText, inHand.KillGoldText, inHand.SpellText }.Any(Printed));

            var inPlay = Bind(def, Copy(def), art, inPlay: true, layout: layout);
            Assert.IsTrue(Printed(inPlay.AttackText) && Printed(inPlay.HealthText));
            Assert.IsFalse(Printed(inPlay.DescriptionText));
        }

        [Test]
        public void Card_HiddenNumbersAppearOnceTheyAreNoLongerWhatIsPainted()
        {
            var def = Guy(cost: 3);
            var art = Art("full", hide: Everything);

            var card = Copy(def);
            Assert.IsFalse(Printed(Bind(def, card, art).CostText));

            card.CurrentCost = 2;
            Assert.AreEqual("2", Bind(def, card, art).CostText.text);
            Assert.IsTrue(Printed(Bind(def, card, art).CostText));

            card.CurrentAttack += 1;
            Assert.IsTrue(Printed(Bind(def, card, art).AttackText));
        }

        [Test]
        public void Card_RenamedByItsArt_ShowsTheOriginalNameToo()
        {
            var def = Guy();
            def.Description = "{name} attacks.";
            var view = Bind(def, null, Art("alt", name: "Fancy Guy"));

            Assert.AreEqual("Fancy Guy", view.NameText.text);
            Assert.AreEqual("Test Guy", view.OriginalNameText.text);
            Assert.IsTrue(Printed(view.OriginalNameText));
            Assert.AreEqual("Fancy Guy attacks.", view.DescriptionText.text);
        }

        /// <summary>What a label says, without its colour and bold tags.</summary>
        private static string Plain(UnityEngine.UI.Text label) =>
            System.Text.RegularExpressions.Regex.Replace(label.text, "<[^>]+>", "");

        [Test]
        public void Card_PrintsItsAbilities_ThenItsOtherText_ThenFlavor(
            [Values("default", "fullart", "fullcard")] string layout)
        {
            var def = Guy();
            def.Abilities.Add(new AbilityRef { Id = "defend", X = 2 });
            var art = Art("base");

            Assert.AreEqual("Defend 2",
                            Plain(Bind(def, null, art, layout: layout).DescriptionText), "no description needed");

            def.Description = "Aquatic.";
            art.FlavorText = "A guy.";
            var view = Bind(def, null, art, layout: layout);
            Assert.AreEqual("Defend 2\nAquatic.\n\nA guy.", Plain(view.DescriptionText));
            Assert.IsTrue(Printed(view.DescriptionText));
        }

        [Test]
        public void Card_OnlyBasicAbilitiesAreKeywords_TheRestAreSentences()
        {
            var def = Guy();
            def.Abilities.Add(new AbilityRef { Id = "overkill", X = 1 });
            def.Abilities.Add(new AbilityRef { Id = "spoils", X = 1 });

            Assert.AreEqual("Overkill\nWhenever this deals damage to the enemy hero, draw 1 card.",
                            Plain(Bind(def, null, Art("base")).DescriptionText));
        }

        /// <summary>Every shipped ability prints as one or the other, never as nothing
        /// or with a hole where its number goes.</summary>
        [Test]
        public void AbilityLine_CoversEveryShippedAbility()
        {
            var ids = System.Text.RegularExpressions.Regex.Matches(
                    System.IO.File.ReadAllText("Assets/GameData/abilities.json"), "\"abilityId\": \"(\\w+)\"")
                .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.IsNotEmpty(ids);

            foreach (string id in ids)
            {
                string line = CardText.AbilityLine(id, 2);
                string expected = CardText.IsKeyword(id)
                    ? CardText.Keyword(id, 2)
                    : AbilityRuntime.Database.Get(id).Describe(2);
                Assert.AreEqual(expected, line, id);
                StringAssert.DoesNotContain("{", line, id);
                Assert.IsNotEmpty(line, id);
            }
            Assert.AreEqual(9, ids.Count(CardText.IsKeyword), "every keyword is a real ability");
        }

        [Test]
        public void Card_FlavorTextAloneStillPrints()
        {
            var art = Art("base");
            art.FlavorText = "A guy.";

            Assert.AreEqual("A guy.", Plain(Bind(Guy(), null, art).DescriptionText));
            Assert.IsFalse(Printed(Bind(Guy(), null, Art("base")).DescriptionText), "nothing to say at all");
        }

        [Test]
        public void Card_PrintsAbilitiesItGainedDuringTheMatch()
        {
            var def = Guy();
            var card = Copy(def);
            card.Abilities.Add(new AbilityRef { Id = "lifesteal", X = 1 });

            Assert.AreEqual("Lifesteal 1", Plain(Bind(def, card, Art("base"), inPlay: true).DescriptionText));
        }

        [TestCase("defend", 2, "Defend 2")]
        [TestCase("pierce", 1, "Pierce", Description = "its number means nothing")]
        [TestCase("dodge", 5, "Dodge 50%", Description = "it counts in tens of percent")]
        public void AbilityKeyword_IsItsNameAndNumber_NeverItsRules(string id, int x, string expected)
        {
            Assert.AreEqual(CardText.Highlight(expected), CardText.AbilityLine(id, x));
        }

        [Test]
        public void AbilityText_MatchesItsNumber()
        {
            Assert.AreEqual("When played, draw 1 card.", AbilityRuntime.Database.Get("draw").Describe(1));
            Assert.AreEqual("When played, draw 2 cards.", AbilityRuntime.Database.Get("draw").Describe(2));
        }

        [Test]
        public void Card_BindsWithEveryPartMissing()
        {
            var root = new GameObject("bare", typeof(RectTransform), typeof(CardView));
            _spawned.Add(root);
            var view = root.GetComponent<CardView>();

            Assert.DoesNotThrow(() => view.Bind(Guy(), null, null));
            Assert.DoesNotThrow(() => view.Bind(Spell(), null, new CardSkin()));
            Assert.DoesNotThrow(() => view.Bind(null, null, null));
            Assert.DoesNotThrow(() => view.Bind(Guy(), Copy(Guy()), new CardSkin { Art = Art("base") }, inPlay: true));
        }

        // ---------- Cropping ----------

        [Test]
        public void CropRect_FillsTheWindowWithoutStretching()
        {
            var middle = new Vector2(0.5f, 0.5f);

            // A square picture in a window twice as wide as tall: full width, half the height.
            Assert.AreEqual(new Rect(0, 25, 100, 50), UiSprites.CropRect(new Vector2(100, 100), 2f, middle));
            // A wide one in a square window: full height, the middle.
            Assert.AreEqual(new Rect(150, 0, 100, 100), UiSprites.CropRect(new Vector2(400, 100), 1f, middle));
            // The right shape already: all of it.
            Assert.AreEqual(new Rect(0, 0, 200, 100), UiSprites.CropRect(new Vector2(200, 100), 2f, middle));
        }

        [Test]
        public void CropRect_FollowsTheFocusPoint_ButStaysOnThePicture()
        {
            // Focus counts down from the TOP; texture rects count up from the bottom.
            Assert.AreEqual(new Rect(0, 200, 100, 100), UiSprites.CropRect(new Vector2(100, 300), 1f, new Vector2(0.5f, 0f)));
            Assert.AreEqual(new Rect(0, 0, 100, 100), UiSprites.CropRect(new Vector2(100, 300), 1f, new Vector2(0.5f, 1f)));
            Assert.AreEqual(new Rect(300, 0, 100, 100), UiSprites.CropRect(new Vector2(400, 100), 1f, new Vector2(1f, 0.5f)));
        }

        // ---------- CardZones ----------

        [Test]
        public void TryAdd_PutsCardInEachZoneAndEmitsEvent()
        {
            var state = new GameState(seed: 1);
            var events = new List<GameEvent>();
            var player = state.Players[0];

            var deckCard = CardFactory.Create(state, Guy(), 0);
            var handCard = CardFactory.Create(state, Guy(), 0);

            Assert.IsTrue(CardZones.TryAdd(state, deckCard, CardZone.Deck, events, out _));
            Assert.IsTrue(CardZones.TryAdd(state, handCard, CardZone.Hand, events, out _));

            Assert.Contains(deckCard, player.Deck);
            Assert.Contains(handCard, player.cardsInHand);
            Assert.AreEqual(2, events.Count);
            Assert.IsInstanceOf<CardGrantedEvent>(events[0]);
        }

        [Test]
        public void TryPlaceInLane_UsesFirstEmptySlotAndRejectsWhenFull()
        {
            var state = new GameState(seed: 1); // 5 lanes, 2 slots per side
            var events = new List<GameEvent>();
            var def = Guy();

            var first = CardFactory.Create(state, def, 0);
            var second = CardFactory.Create(state, def, 0);
            var third = CardFactory.Create(state, def, 0);

            Assert.IsTrue(CardZones.TryPlaceInLane(state, first, 0, -1, events, out _));
            Assert.IsTrue(CardZones.TryPlaceInLane(state, second, 0, -1, events, out _));
            Assert.AreSame(first, state.Lanes[0].P1.Slots[0]);
            Assert.AreSame(second, state.Lanes[0].P1.Slots[1]);

            Assert.IsFalse(CardZones.TryPlaceInLane(state, third, 0, -1, events, out string error));
            StringAssert.Contains("full", error);
        }

        [Test]
        public void TryPlaceInLane_RejectsTakenOrInvalidSlots()
        {
            var state = new GameState(seed: 1);
            var def = Guy();
            var a = CardFactory.Create(state, def, 1);
            var b = CardFactory.Create(state, def, 1);

            Assert.IsTrue(CardZones.TryPlaceInLane(state, a, 2, 0, null, out _));
            Assert.AreSame(a, state.Lanes[2].P2.Slots[0], "owner 1 goes to the P2 side");

            Assert.IsFalse(CardZones.TryPlaceInLane(state, b, 2, 0, null, out _), "slot taken");
            Assert.IsFalse(CardZones.TryPlaceInLane(state, b, 99, 0, null, out _), "lane out of range");
        }
    }
}
