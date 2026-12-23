using System;
using UnityEngine;

namespace Game.Client.View
{
    /// <summary>
    /// Reports every press of the pointer, wherever it lands, while its object is
    /// active. For "click anywhere else to close" without a screen-sized button
    /// over everything, which would swallow the click it reports.
    /// </summary>
    public class PointerPressRelay : MonoBehaviour
    {
        /// <summary>Raised with the pointer's position in screen pixels.</summary>
        public Action<Vector2> Pressed;

        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            var pointer = UnityEngine.InputSystem.Pointer.current;
            if (pointer != null && pointer.press.wasPressedThisFrame) Pressed?.Invoke(pointer.position.ReadValue());
#else
            if (Input.GetMouseButtonDown(0)) Pressed?.Invoke(Input.mousePosition);
#endif
        }
    }
}
