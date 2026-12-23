#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace Game.Cards.EditorTools {

    /// <summary>
    /// Import settings for the game's pictures, applied to every PNG as it comes in
    /// — so dropping a file in is all there is to adding art, and nobody has to
    /// remember a checkbox. Left to Unity's defaults, a 300x440 pack was resampled
    /// to 256x512, transparent edges picked up a dark fringe, and big art shrunk
    /// onto a small board slot shimmered.
    ///
    /// Filter mode is deliberately left alone: the hero portrait is pixel art and
    /// wants its hard edges.
    /// </summary>
    public class ArtImportRules : AssetPostprocessor {

        // Drawn much smaller than their files (a board card is under half size), so
        // they get mipmaps: ready-made smaller copies that keep them from shimmering.
        static readonly string[] ShrunkOnScreen = {
            "Assets/GameData/art/",
            "Assets/Resources/UI/class/",
        };
        const string UiDir = "Assets/Resources/UI/";

        /// <summary>Raise this after changing a rule: Unity then re-imports every
        /// picture with the new ones.</summary>
        public override uint GetVersion() => 1;

        void OnPreprocessTexture() {
            bool shrunk = System.Array.Exists(ShrunkOnScreen, dir => assetPath.StartsWith(dir));
            if (!shrunk && !assetPath.StartsWith(UiDir)) return;

            var importer = (TextureImporter)assetImporter;
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = shrunk;
            importer.wrapMode = TextureWrapMode.Clamp;
        }
    }
}
#endif
