using UnityEngine;

namespace Game.Client.View
{
    /// <summary>
    /// A hero's picture in a given skin: Resources/UI/heroes/{heroId}__{skinId}.png.
    /// Dropping the file in is all it takes. A skin with no picture yet shows the
    /// hero's normal one, and a hero with none shows the old stand-in portrait.
    /// </summary>
    public static class HeroPortraits
    {
        public static Sprite For(string heroId, string skinId = null)
        {
            Sprite sprite = null;
            if (!string.IsNullOrEmpty(heroId))
            {
                if (!string.IsNullOrEmpty(skinId)) sprite = UiSprites.Load($"heroes/{heroId}__{skinId}");
                if (sprite == null) sprite = UiSprites.Load($"heroes/{heroId}__{Game.Core.Heroes.HeroSkin.BaseId}");
            }
            return sprite != null ? sprite : UiSprites.Load("hero_default");
        }
    }
}
