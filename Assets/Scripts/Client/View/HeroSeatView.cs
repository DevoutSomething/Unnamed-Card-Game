using System;
using System.Linq;
using Game.Core.Heroes;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The hero half of one player's seat: a big portrait in the equipped skin, the
    /// hero's name, the classes it drafts, the skin's name, and a list to pick
    /// another hero from. Shared by the local lobby and the online room, so a hero
    /// looks the same wherever you choose it.
    ///
    /// It only draws what <see cref="Show"/> is given, and says which hero was
    /// picked; the screen around it decides what that means.
    /// </summary>
    public class HeroSeatView
    {
        // Layout (easily changeable), top to bottom
        const float PortraitSize = 320f;
        const float NameTop = PortraitSize + 12f, NameH = 40f;
        const float ClassesTop = NameTop + NameH + 4f, ClassesH = 24f;
        const float SkinTop = ClassesTop + ClassesH, SkinH = 22f;
        const float ListTop = SkinTop + SkinH + 10f, ListH = 52f;

        /// <summary>How tall the whole block is, for the card around it.</summary>
        public const float Height = ListTop + ListH;

        readonly float _width;
        readonly Image _portrait;
        readonly Text _name, _classes, _skin;
        readonly UiDropdown _list;
        bool _interactable = true;

        /// <param name="top">The block's top edge, down from the parent's (a negative y).</param>
        /// <param name="onPick">Told the hero id a player picks from the list.</param>
        public HeroSeatView(Transform parent, float top, float width, Action<string> onPick)
        {
            _width = width;
            var topCentre = new Vector2(0.5f, 1f);
            var root = UiKit.Rect(parent, "HeroSeat", topCentre, new Vector2(0f, top), new Vector2(width, Height));

            var portrait = UiKit.Rect(root, "Portrait", topCentre, Vector2.zero, new Vector2(PortraitSize, PortraitSize));
            _portrait = portrait.gameObject.AddComponent<Image>();
            _portrait.preserveAspect = true;
            _portrait.raycastTarget = false;

            _name = UiKit.Label(root, "HeroName", "", 32, UiKit.Ink, topCentre, new Vector2(0f, -NameTop),
                                new Vector2(width, NameH), TextAnchor.MiddleCenter, FontStyle.Bold);
            _classes = UiKit.Label(root, "Classes", "", 17, UiKit.InkDim, topCentre, new Vector2(0f, -ClassesTop),
                                   new Vector2(width, ClassesH), TextAnchor.MiddleCenter);
            _skin = UiKit.Label(root, "Skin", "", 15, UiKit.Warn, topCentre, new Vector2(0f, -SkinTop),
                                new Vector2(width, SkinH), TextAnchor.MiddleCenter);

            // Filled once, here: the online room redraws whenever anything happens,
            // and refilling an open list would pull it out from under the mouse.
            _list = UiDropdown.Create(root, "HeroList", "Choose a hero", topCentre, new Vector2(0f, -ListTop),
                                      new Vector2(width, ListH), onPick, fontSize: 19);
            _list.SetOptions(HeroRuntime.Database.All.Select(hero => new UiDropdown.Option(
                hero.HeroId, hero.DisplayName, ClassesOf(hero), HeroPortraits.For(hero.HeroId))));
        }

        /// <param name="skinId">The equipped skin; null = the hero's normal look.</param>
        /// <param name="mayChange">False hides the list: not your seat.</param>
        /// <param name="interactable">False greys it out: yours, but not right now.</param>
        public void Show(string heroId, string skinId, bool mayChange, bool interactable = true)
        {
            HeroDefinition hero = null;
            bool known = !string.IsNullOrEmpty(heroId) && HeroRuntime.Database.TryGet(heroId, out hero);

            _portrait.sprite = HeroPortraits.For(heroId, skinId);
            _portrait.enabled = _portrait.sprite != null;   // an Image with no picture is a white square
            string name = known ? hero.DisplayName : string.IsNullOrEmpty(heroId) ? "No hero" : heroId;
            UiKit.SetFitted(_name, name, _width);
            UiKit.SetFitted(_classes, known ? $"Drafts {ClassesOf(hero)}" : "", _width);
            UiKit.SetFitted(_skin, known ? SkinName(hero, skinId) : "", _width);

            _list.gameObject.SetActive(mayChange && HeroRuntime.Database.Count > 1);
            // Only on a real change, for the same reason the list is filled once.
            string choice = known ? heroId : null;
            if (_list.Selected != choice) _list.SetSelected(choice);
            if (known) _list.SetIcon(heroId, _portrait.sprite);   // the same face as the big portrait
            if (_interactable != interactable) _list.SetInteractable(interactable);
            _interactable = interactable;
        }

        static string ClassesOf(HeroDefinition hero) =>
            string.Join(" + ", hero.Archetypes.Where(a => a != Game.Cards.Archetype.Colorless).Distinct());

        /// <summary>Blank for the normal look, and for a skin this build doesn't have
        /// (its picture falls back to the normal one too).</summary>
        static string SkinName(HeroDefinition hero, string skinId)
        {
            if (string.IsNullOrEmpty(skinId) || skinId == HeroSkin.BaseId) return "";
            return hero.Skins.FirstOrDefault(s => s.SkinId == skinId)?.Name ?? "";
        }
    }
}
