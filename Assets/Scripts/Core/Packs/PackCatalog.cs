using System.Collections.Generic;

namespace Game.Core.Packs
{
    /// <summary>
    /// Every pack, keyed by id — the generated ones first, then any written by
    /// hand. Nothing registers itself; both lists are static, so the catalog is
    /// fixed at compile time and identical on both machines of an online match.
    ///
    /// To ADD a pack: edit tools/packs/catalog.py and run
    /// `python tools/gen_packs.py`. Unity recompiles on its own — no Import
    /// All, no baking. See docs/MAKING_PACKS.md.
    /// </summary>
    public static class PackCatalog
    {
        static List<PackDefinition> _all;
        static Dictionary<string, PackDefinition> _byId;

        public static IReadOnlyList<PackDefinition> All
        {
            get { Build(); return _all; }
        }

        public static PackDefinition Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            Build();
            return _byId.TryGetValue(id, out var pack) ? pack : null;
        }

        static void Build()
        {
            if (_all != null) return;
            _all = new List<PackDefinition>();
            _byId = new Dictionary<string, PackDefinition>();
            Add(PackCatalogGenerated.Packs);
            Add(PackCatalogManual.Packs);
        }

        static void Add(IReadOnlyList<PackDefinition> packs)
        {
            if (packs == null) return;
            foreach (var pack in packs)
            {
                if (pack == null || string.IsNullOrEmpty(pack.Id)) continue;
                // A hand-written pack reusing a generated id would shadow it
                // silently, so the first one registered wins and the clash is
                // left visible rather than merged.
                if (_byId.ContainsKey(pack.Id)) continue;
                _all.Add(pack);
                _byId[pack.Id] = pack;
            }
        }
    }
}
