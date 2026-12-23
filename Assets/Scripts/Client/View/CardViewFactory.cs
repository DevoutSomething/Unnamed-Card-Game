using Game.Cards;
using Game.Core.State;
using UnityEngine;

namespace Game.Client.View
{
    /// <summary>
    /// Spawns the on-screen visual for a CardInstance: looks up its definition
    /// (CardDatabase) and skin (CardSkinLibrary), instantiates the skin's layout
    /// prefab, and binds the data. This is the seam between the UnityEngine-free
    /// game state and the rendered UI.
    /// </summary>
    public static class CardViewFactory
    {
        /// <param name="inPlay">The card is on the board. Attack and health always
        /// show there, even on an art that leaves them off.</param>
        public static CardView Spawn(CardInstance inst, Transform parent,
                                     CardDatabase db, CardSkinLibrary skins, bool inPlay = false)
        {
            if (inst == null)
            {
                Debug.LogError("CardViewFactory: CardInstance is null");
                return null;
            }

            var def = db?.Get(inst.DefinitionId);
            if (def == null)
                Debug.LogWarning($"CardViewFactory: no definition for '{inst.DefinitionId}' — rendering raw id.");

            CardSkin skin = skins != null ? skins.Resolve(def, inst) : new CardSkin();

            var layout = skin.Layout != null ? skin.Layout : skins?.DefaultLayout;
            var template = layout != null ? layout.Template : null;
            if (template == null)
            {
                Debug.LogError("CardViewFactory: no card layout prefab. Run Cards > Setup > Build Card Layouts, " +
                               "then Cards > Pipeline > Import All.");
                return null;
            }

            var view = Object.Instantiate(template, parent).GetComponent<CardView>();
            if (view == null)
            {
                Debug.LogError($"CardViewFactory: layout prefab '{template.name}' has no CardView component.");
                return null;
            }
            view.Bind(def, inst, skin, inPlay);
            return view;
        }
    }
}
