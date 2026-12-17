using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.ComApi;
using Autodesk.Navisworks.Api.Interop.ComApi;

namespace NavisHelper.Core.Import
{
    // Use on the Navisworks thread with the document/state used to build the batch plan.
    internal sealed class NavisworksCustomPropertyStore : ICustomPropertyStore<ModelItem>
    {
        private readonly InwOpState10 state;
        internal NavisworksCustomPropertyStore(InwOpState10 state)
        { this.state = state ?? throw new ArgumentNullException(nameof(state)); }

        public IReadOnlyList<CustomPropertyTab> ReadTabs(ModelItem item)
        { return Attributes(Node(item)).Select(a => a.Item2).ToList().AsReadOnly(); }

        public IReadOnlyList<CustomPropertyValue> ReadProperties(ModelItem item, CustomPropertyTab tab)
        {
            var attribute = Resolve(Attributes(Node(item)), tab);
            if (attribute == null) throw new StalePropertySnapshotException();
            return Values(attribute.Item1);
        }

        public Action PrepareWrite(ModelItem item, CustomPropertyTab tab, IReadOnlyList<CustomPropertyValue> before,
            IReadOnlyList<CustomPropertyValue> properties)
        {
            var vector = (InwOaPropertyVec)state.ObjectFactory(nwEObjectType.eObjectType_nwOaPropertyVec, null, null);
            foreach (var value in properties)
            {
                var property = (InwOaProperty)state.ObjectFactory(nwEObjectType.eObjectType_nwOaProperty, null, null);
                property.name = value.InternalName;
                property.UserName = value.DisplayName;
                property.value = value.Value; // Preserve the original scalar variant; never format untouched values.
                vector.Properties().Add(property);
            }

            // Factory calls precede the last snapshot check. Resolve the user-only index immediately before SetUserDefined.
            var node = Node(item);
            var current = Resolve(Attributes(node), tab);
            if (before == null ? current != null
                : current == null || !CustomPropertyWriter<ModelItem>.SameValues(Values(current.Item1), before))
                throw new StalePropertySnapshotException();
            int index = current == null ? 0 : current.Item2.UserIndex;
            var internalName = CustomPropertyWriter<ModelItem>.AsciiName(tab.InternalName);
            return () => node.SetUserDefined(index, tab.DisplayName, internalName, vector);
        }

        private InwGUIPropertyNode2 Node(ModelItem item)
        {
            // The SDK Boolean is b_show_internal; include internal tabs in collision checks.
            return (InwGUIPropertyNode2)state.GetGUIPropertyNode(ComApiBridge.ToInwOaPath(item), true)
                ?? throw new InvalidOperationException("MissingPropertyNode");
        }

        private static List<Tuple<InwGUIAttribute2, CustomPropertyTab>> Attributes(InwGUIPropertyNode2 node)
        {
            var result = new List<Tuple<InwGUIAttribute2, CustomPropertyTab>>();
            int userIndex = 0;
            foreach (InwGUIAttribute2 attribute in node.GUIAttributes())
            {
                bool user = attribute.UserDefined;
                // COM reports the same class for all override categories, not the supplied tab ID.
                var display = attribute.ClassUserName;
                var internalName = attribute.ClassName;
                if (user && internalName == "LcOaPropOverrideCat") internalName = display;
                var tab = new CustomPropertyTab(user, user ? ++userIndex : 0, display, internalName);
                result.Add(Tuple.Create(attribute, tab));
            }
            return result;
        }

        private static Tuple<InwGUIAttribute2, CustomPropertyTab> Resolve(
            List<Tuple<InwGUIAttribute2, CustomPropertyTab>> attributes, CustomPropertyTab expected)
        {
            var matches = attributes.Where(a => Alias(a.Item2.DisplayName, expected.DisplayName)
                || Alias(a.Item2.InternalName, expected.DisplayName) || Alias(a.Item2.DisplayName, expected.InternalName)
                || Alias(a.Item2.InternalName, expected.InternalName)).ToList();
            if (matches.Count == 0) return null;
            if (matches.Count != 1 || !matches[0].Item2.UserDefined || matches[0].Item2.DisplayName != expected.DisplayName
                || matches[0].Item2.InternalName != expected.InternalName)
                throw new StalePropertySnapshotException();
            return matches[0];
        }

        private static IReadOnlyList<CustomPropertyValue> Values(InwGUIAttribute2 attribute)
        {
            var result = new List<CustomPropertyValue>();
            foreach (InwOaProperty property in attribute.Properties())
                result.Add(new CustomPropertyValue(property.UserName, property.name, property.value));
            return result.AsReadOnly();
        }

        private static bool Alias(string left, string right)
        { return string.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
    }
}
