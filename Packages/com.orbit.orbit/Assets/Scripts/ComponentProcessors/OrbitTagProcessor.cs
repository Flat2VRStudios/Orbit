namespace Orbit.ComponentProcessors {
    using System;
    using System.Collections.Generic;
    using Components;
    using Parser;
    using TypeSetters;

    public class OrbitTagProcessor : ComponentProcessor<OrbitTag> {
        public override Dictionary<string, TypeSetter<OrbitTag>> Setters => new() {
            {"ID", new StringSetter<OrbitTag>(SetID) },
        };

        private void SetID(OrbitTag component, string id) {
            try {
                CurrentData.SetValue(id, component);
            } catch(Exception ex) when(CurrentData.TryGetValueFromID(id, out UIValue existing)) {
                //An ID is stored with the UIValues of its scope, so an ID named like a member of the host gets written into that member
                string owner = CurrentData.Host == null ? "this scope" : $"'{CurrentData.Host.GetType().Name}'";
                throw new Exception($"ID '{id}' on '{component.name.Replace("(Clone)", "")}' is also the name of a {existing.GetValueType().Name} value of {owner}, so the tag cannot be stored under it -- IDs share their names with the UIValues of the host, rename the ID or the value", ex);
            }
        }
    }
}
