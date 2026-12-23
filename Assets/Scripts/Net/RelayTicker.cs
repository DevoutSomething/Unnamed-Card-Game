using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Drives every live RelayDriver once per frame, and frees them when the game
    /// closes. It exists because a connection outlives the object that asked for
    /// it: after a goodbye, the driver still needs a few frames to deliver it.
    /// Created by the first RelayDriver; survives scene changes.
    /// </summary>
    public class RelayTicker : MonoBehaviour
    {
        private static RelayTicker _instance;
        private readonly List<RelayDriver> _drivers = new List<RelayDriver>();

        public static void Add(RelayDriver driver)
        {
            if (_instance == null)
            {
                var go = new GameObject("RelayTicker") { hideFlags = HideFlags.HideAndDontSave };
                if (Application.isPlaying) DontDestroyOnLoad(go);
                _instance = go.AddComponent<RelayTicker>();
            }
            _instance._drivers.Add(driver);
        }

        private void Update() => TickAll();

        /// <summary>One step for every driver (EditMode tests call this: no Update there).</summary>
        public static void TickAll()
        {
            if (_instance == null) return;
            var drivers = _instance._drivers;
            for (int i = drivers.Count - 1; i >= 0; i--)
                if (!drivers[i].Tick()) drivers.RemoveAt(i);
        }

        private void OnDestroy()
        {
            foreach (var driver in _drivers) driver.Free();   // native memory: nobody else will
            _drivers.Clear();
        }
    }
}
