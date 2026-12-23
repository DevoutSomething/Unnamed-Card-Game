using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Game.Client.View
{
    /// <summary>
    /// Reports pointer enter/exit and nothing else. Unlike EventTrigger it
    /// doesn't implement the click/drag interfaces, so a click still bubbles up
    /// to whatever parent handles it.
    /// </summary>
    public class PointerHoverRelay : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public Action Enter;
        public Action Exit;

        public void OnPointerEnter(PointerEventData eventData) => Enter?.Invoke();
        public void OnPointerExit(PointerEventData eventData) => Exit?.Invoke();

        void OnDisable() => Exit?.Invoke();
    }
}
