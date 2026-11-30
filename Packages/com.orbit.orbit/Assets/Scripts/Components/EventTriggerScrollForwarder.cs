namespace Orbit.Components {
    using System.Collections.Generic;
    using UnityEngine;
    using UnityEngine.EventSystems;

    /// <summary>
    /// An EventTrigger implements IScrollHandler even when it has no Scroll entry, so the mouse wheel stops at the first tag with an EventTrigger and never reaches a ScrollRect above it
    /// This hands the scroll event to the next handler above, EventTriggerProcessor adds it to tags that have an EventTrigger and no other scroll handler
    /// </summary>
    [RequireComponent(typeof(EventTrigger))]
    public class EventTriggerScrollForwarder : MonoBehaviour, IScrollHandler {
        private EventTrigger eventTrigger;

        private void Awake() {
            eventTrigger = GetComponent<EventTrigger>();
        }

        public void OnScroll(PointerEventData eventData) {
            List<EventTrigger.Entry> triggers = eventTrigger.triggers;
            for(int i = 0;i < triggers.Count;i++) {
                if(triggers[i].eventID == EventTriggerType.Scroll) //The trigger uses the scroll event itself
                    return;
            }
            Transform parent = transform.parent;
            if(parent != null)
                ExecuteEvents.ExecuteHierarchy(parent.gameObject, eventData, ExecuteEvents.scrollHandler);
        }
    }
}
