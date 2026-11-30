using Orbit.Components;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using UnityEngine;
using System;

namespace Orbit.Parser {
    using Attributes;
    using Attributes.TagGenerators;
    using ComponentProcessors;
    using Components;
    using Exceptions;
    using Macros;
    using System.Diagnostics;
    using Util;
    using Debug = UnityEngine.Debug;

    public class OrbitParser {
        internal const char RETRIEVE_VALUE_PREFIX = '~';
        internal const char PARENT_HOST_VALUE_PREFIX = '^';
        internal const char NEGATE_VALUE_PREFIX = '!';
        internal const char RESOURCE_VALUE_PREFIX = '@';
        internal const char GLOBAL_VALUE_PREFIX = '$';

        internal const string DEFAULTS_PROPERTY = "Defaults";

        internal const BindingFlags HOST_FLAGS =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static OrbitParser parser;

        public static OrbitParser DefaultParser {
            get {
                if(parser == null) {
                    parser = new OrbitParser();
#if ORBIT_BENCHMARK
                    Stopwatch stopwatch = new();
                    stopwatch.Start();
#endif
                    parser.Init(OrbitConfig.Config);
#if ORBIT_BENCHMARK
                    stopwatch.Stop();
                    Debug.Log($"Orbit Init: {stopwatch.ElapsedMilliseconds}ms");
#endif
                }

                return parser;
            }
        }

        public List<ComponentProcessor> ComponentProcessors { get; set; }
        public Dictionary<string, Macro> Macros { get; set; }
        public Dictionary<string, GameObject> Prefabs { get; set; }
        
        public Dictionary<string, Color> ColorDefinitions { get; set; } = new();
        public Dictionary<string, UIValue> Globals { get; set; } = new();

        private XmlDocument doc = new();
        private XmlReaderSettings readerSettings = new();
        private Dictionary<string, List<(ComponentProcessor,int)>> processorPrefabCache = new();
        private Stack<Dictionary<string, TagParameters.BoundData>> parameterDataPool = new();
        private List<Component> reusableComponentList = new();
        private HashSet<(string, string)> checkedAttributes = new();

        public Func<string, UIValue> DynamicGlobalBuilder;

        public XmlDocument XmlDocument => doc;

        public virtual void Init(OrbitConfig config) {
            readerSettings.IgnoreComments = true;
            ComponentProcessors = UtilReflection.GetAllSubclasses<ComponentProcessor>();
            Macros = new Dictionary<string, Macro>();
            Prefabs = new Dictionary<string, GameObject>();
            foreach(Macro macro in UtilReflection.GetAllSubclasses<Macro>()) {
                macro.Parser = this;
                Macros.TryAdd(macro.Tag, macro);
            }
            ColorDefinitions.Clear();
            foreach(OrbitConfig.ColorDefintion colorDef in config.Colors) {
                DefineColor(colorDef.name, colorDef.color);
            }
        }

        public void SetGlobal<T>(string name, T value) {
            if(Globals.TryGetValue(name, out UIValue uiValue)) {
                uiValue.SetValue(value);
                return;
            }
            Globals[name] = new DefinedUIValue<T>(null, value);
        }

        public void DefineColor(string name, Color color) {
            ColorDefinitions[name] = color;
        }

        public void AddAssemblyTypes(Assembly assembly) {
            ComponentProcessors.AddRange(UtilReflection.GetAllSubclasses<ComponentProcessor>(assembly));
            foreach(Macro macro in UtilReflection.GetAllSubclasses<Macro>(assembly)) {
                macro.Parser = this;
                Macros.Add(macro.Tag, macro);
            }
        }

        public XmlNode ParseXML(string content) {
            doc.Load(XmlReader.Create(new StringReader(content), readerSettings));
            return doc;
        }

        public OrbitRenderData Parse(string content, GameObject parent, object host = null,
            OrbitRenderData parentData = null) {
            return Parse(ParseXML(content), parent, host, parentData);
        }

        public OrbitRenderData Parse(XmlNode parentNode, GameObject parent, object host = null,
            OrbitRenderData parentData = null, Action<OrbitRenderData> preParse = null) {
#if ORBIT_BENCHMARK
            Stopwatch parseStopWatch = new();
            parseStopWatch.Start();
#endif
            
            OrbitRenderData renderData = new() {
                Host = host,
                ParentRenderData = parentData,
                Parser = this,
                RootParent = parent
            };

            List<(string, FieldInfo)> viewComponentFields = null;
            List<(string, PropertyInfo)> viewComponentProperties = null;
            if(host != null) {
                OrbitClassAttribute classAttribute = host.GetType().GetCustomAttribute<OrbitClassAttribute>();
                OrbitMemberAccess accessFlags = classAttribute?.Access ?? OrbitMemberAccess.None;
                List<(string, FieldInfo)> eventEmitterFields = null;
                foreach(FieldInfo fieldInfo in host.GetType().GetFields(HOST_FLAGS)) {
                    ViewComponentAttribute viewComponent = fieldInfo.GetCustomAttribute<ViewComponentAttribute>(true);
                    if(viewComponent != null) {
                        if(viewComponentFields == null)
                            viewComponentFields = new();
                        viewComponentFields.Add((viewComponent.ID,fieldInfo));
                    }
                    
                    EventEmitterAttribute eventEmitter = fieldInfo.GetCustomAttribute<EventEmitterAttribute>(true);
                    if(eventEmitter != null) {
                        fieldInfo.SetValue(host, new Action(() => renderData.EmitEvent(eventEmitter.ID)));
                        if(eventEmitterFields == null)
                            eventEmitterFields = new();
                        eventEmitterFields.Add((eventEmitter.ID, fieldInfo));
                    }
                    
                    ValueIDAttribute valueID = fieldInfo.GetCustomAttribute<ValueIDAttribute>(true);
                    string id = null;
                    if(valueID != null)
                        id = valueID.ID ?? fieldInfo.Name;
                    foreach(TagGenerator tagGenerator in fieldInfo.GetCustomAttributes<TagGenerator>(true)) {
                        //Allows UIValues to be made implicitly by presence of a tag generator attribute without ValueID
                        id ??= fieldInfo.Name;
                        renderData.TagGenerators.Add((id, tagGenerator));
                    }
                    if(fieldInfo.IsPublic && (accessFlags & OrbitMemberAccess.PublicField) != 0 ||
                       !fieldInfo.IsPublic && (accessFlags & OrbitMemberAccess.PrivateField) != 0)
                        id = fieldInfo.Name;
                    if(id == null)
                        continue;
                    renderData.Values.Add(id, new UIFieldValue(renderData, fieldInfo));
                }
                renderData.EventEmitterFields = eventEmitterFields;

                foreach(PropertyInfo propInfo in host.GetType().GetProperties(HOST_FLAGS)) {
                    ViewComponentAttribute viewComponent = propInfo.GetCustomAttribute<ViewComponentAttribute>(true);
                    if(viewComponent != null) {
                        if(viewComponentProperties == null)
                            viewComponentProperties = new();
                        viewComponentProperties.Add((viewComponent.ID,propInfo));
                    }
                    
                    ValueIDAttribute valueID = propInfo.GetCustomAttribute<ValueIDAttribute>(true);
                    string id = null;
                    if(valueID != null)
                        id = valueID.ID ?? propInfo.Name;
                    foreach(TagGenerator tagGenerator in propInfo.GetCustomAttributes<TagGenerator>(true)) {
                        //Allows UIValues to be made implicitly by presence of a tag generator attribute without ValueID
                        id ??= propInfo.Name;
                        renderData.TagGenerators.Add((id, tagGenerator));
                    }
                    //A set-only property or an indexer has no getter that can be read as a UIValue, OrbitClass access skips these
                    bool readable = propInfo.GetMethod != null && propInfo.GetIndexParameters().Length == 0;
                    if(readable && (propInfo.GetMethod.IsPublic && (accessFlags & OrbitMemberAccess.PublicProperty) != 0 ||
                       !propInfo.GetMethod.IsPublic && (accessFlags & OrbitMemberAccess.PrivateProperty) != 0))
                        id = propInfo.Name;
                    if(id == null)
                        continue;
                    if(!readable)
                        throw new Exception($"'{host.GetType().Name}.{propInfo.Name}' is used as the UIValue '{id}' but has no getter Orbit can read (it is set-only or an indexer) -- give it a getter or remove the attribute");
                    UIPropertyValue uiPropertyValue = new(renderData, propInfo);
                    renderData.Values.Add(id, uiPropertyValue);
                    renderData.Properties.Add(propInfo.Name, uiPropertyValue);
                }

                foreach(MethodInfo methodInfo in host.GetType().GetMethods(HOST_FLAGS)) {
                    ValueIDAttribute valueID = methodInfo.GetCustomAttribute<ValueIDAttribute>(true);
                    string id = null; //This ID will store a UIFunction for the method
                    if(valueID != null)
                        id = valueID.ID ?? methodInfo.Name;
                    foreach(TagGenerator tagGenerator in methodInfo.GetCustomAttributes<TagGenerator>(true)) {
                        //Allows UIValues to be made implicitly by presence of a tag generator attribute without ValueID
                        id ??= methodInfo.Name;
                        renderData.TagGenerators.Add((id, tagGenerator));
                    }
                    if(methodInfo.IsPublic && (accessFlags & OrbitMemberAccess.PublicProperty) != 0 ||
                       !methodInfo.IsPublic && (accessFlags & OrbitMemberAccess.PrivateProperty) != 0)
                        id = methodInfo.Name;
                    if(id != null)
                        renderData.SetValue(id, new UIFunction(renderData, methodInfo));
                    ListenForAttribute listenFor = methodInfo.GetCustomAttribute<ListenForAttribute>(true);
                    string events = listenFor?.Events ?? id; //If an id is present with no ListenForAttribute then listen for the id, allows using ValueIDAttribute and TagGenerator Attributes to be used to listen for events, and allows [ValueID] alone to listen for the method name
                    if(events == null)
                        continue;
                    if(methodInfo.GetParameters().Length == 1)
                        renderData.AddChildEvent(events,
                            (host) => methodInfo.Invoke(renderData.Host, ArrayParameters<object>.Single(host)));
                    else
                        renderData.AddEvent(events,
                            () => methodInfo.Invoke(renderData.Host, Array.Empty<object>()));
                }
            }

            renderData.Values.Add("this", new UIHostValue(renderData));
            renderData.AddEvent("RefreshAll", renderData.RefreshAllValues);
            renderData.EmitEvent("PreParse");

            preParse?.Invoke(renderData);

            Stopwatch renderNodesStopwatch = new();
            renderNodesStopwatch.Start();
            foreach (XmlNode node in parentNode.ChildNodes) {
                RenderNode(node, parent, renderData);
            }
            renderNodesStopwatch.Stop();

            if(viewComponentFields != null) {
                foreach((string valueID, FieldInfo fieldInfo) in viewComponentFields) {
                    UIValue value = renderData.GetValueFromID(valueID);
                    void UpdateViewComponent() {
                        fieldInfo.SetValue(host, value.GetValue<OrbitTag>().FindComponent(fieldInfo.FieldType));
                    }
                    value.OnChange += UpdateViewComponent;
                    UpdateViewComponent();
                }
            }
            
            if(viewComponentProperties != null) {
                foreach((string valueID, PropertyInfo propInfo) in viewComponentProperties) {
                    UIValue value = renderData.GetValueFromID(valueID);
                    void UpdateViewComponent() {
                        propInfo.SetValue(host, value.GetValue<OrbitTag>().FindComponent(propInfo.PropertyType));
                    }
                    value.OnChange += UpdateViewComponent;
                    UpdateViewComponent();
                }
            }
            renderData.EmitEvent("PostParse");
#if ORBIT_BENCHMARK
            parseStopWatch.Stop();
            Debug.Log($"Parsed {host.GetType().Name} in {parseStopWatch.ElapsedMilliseconds}ms {renderNodesStopwatch.ElapsedMilliseconds}ms");
#endif
            return renderData;
        }
        
        public void RenderNode(XmlNode node, GameObject parent, OrbitRenderData renderData) {
            //Anything thrown while rendering a node is rethrown once with where it happened, the node closest to the error is the one that gets reported
            try {
                RenderNodeUnchecked(node, parent, renderData);
            } catch(OrbitParseException ex) when(!ex.HasLocation) {
                throw new OrbitParseException(ex.InnerException, ex.Attribute, DescribeLocation(node, ex.Attribute, renderData));
            } catch(Exception ex) when(!(ex is OrbitParseException)) {
                throw new OrbitParseException(ex, null, DescribeLocation(node, null, renderData));
            }
        }

        private static string DescribeLocation(XmlNode node, string attribute, OrbitRenderData renderData) {
            string path = null;
            for(XmlNode current = node; current != null && current.NodeType != XmlNodeType.Document; current = current.ParentNode) {
                string name = current.Name;
                if(current.ParentNode != null) {
                    int index = 0, count = 0;
                    foreach(XmlNode sibling in current.ParentNode.ChildNodes) {
                        if(sibling.Name != current.Name) continue;
                        count++;
                        if(sibling == current) index = count;
                    }
                    if(count > 1) name = $"{name}[{index}]"; //Counted from 1 among the siblings with the same name
                }
                path = path == null ? name : $"{name}/{path}";
            }
            string location = $"at <{path}";
            string id = node.Attributes?["ID"]?.Value;
            if(id != null) location += $" ID=\"{id}\"";
            location += ">";
            if(attribute != null) {
                string value = node.Attributes?[attribute]?.Value;
                location += value == null ? $", attribute {attribute} (from Defaults)" : $", attribute {attribute}=\"{value}\"";
            }
            OrbitRenderData rootData = renderData;
            while(rootData.ParentRenderData != null)
                rootData = rootData.ParentRenderData;
            if(rootData.Host != null) location = $"in {rootData.Host.GetType().Name} {location}";
            if(renderData != rootData && renderData.Host != null) location += $", host {renderData.Host.GetType().Name}";
            return location;
        }

        private void RenderNodeUnchecked(XmlNode node, GameObject parent, OrbitRenderData renderData) {
            if(!parameterDataPool.TryPop(out Dictionary<string, TagParameters.BoundData> parameterData))
                parameterData = new();
            TagParameters parameters = new() {
                RenderData = renderData,
                Node = node,
                Data = parameterData
            };
            parameters.DefaultData = renderData.CurrentDefaultProperties;
            if(node.NodeType != XmlNodeType.Element) { //Only elements have attributes and can be rendered
                if(node.NodeType == XmlNodeType.Text || node.NodeType == XmlNodeType.CDATA)
                    throw new Exception($"Text inside an element is not supported, found '{node.Value.Trim()}' in <{node.ParentNode?.Name}>");
                parameterDataPool.Push(parameterData);
                return; //An <?xml ?> declaration or something else with nothing to render
            }
            foreach(XmlAttribute attribute in node.Attributes) {
                if(attribute.Name == DEFAULTS_PROPERTY) {
                    TagParameters.BoundData boundDefaults = TagParameters.BoundData.FromString(renderData, attribute.Value);
                    if(boundDefaults.boundValue == null)
                        throw new Exception($"Expected bound value for '{DEFAULTS_PROPERTY}'");
                    parameters.DefaultData = boundDefaults.boundValue.GetValue<Dictionary<string, TagParameters.BoundData>>();
                    continue;
                }
                try {
                    parameters.Data[attribute.Name] = TagParameters.BoundData.FromString(renderData, attribute.Value);
                } catch(Exception ex) {
                    throw new OrbitParseException(ex, attribute.Name);
                }
            }
            parameters.Node = node;
            
            if(Macros.TryGetValue(node.Name, out Macro macro)) {
                RenderMacroNode(macro, parent, parameters);
                return;
            }
            RenderTagNode(parent, parameters);
            parameterData.Clear();
            parameterDataPool.Push(parameterData);
        }

        private void RenderTagNode(GameObject parent, TagParameters parameters) {
            XmlNode node = parameters.Node;
            GameObject nodeGO = CreatePrefab(node.Name, parent);
            OrbitTag orbitTag = nodeGO.GetComponent<OrbitTag>();
            if(orbitTag == null)
                throw new Exception($"'OrbitPrefabs/{node.Name}' is missing it's {nameof(OrbitTag)} component");
            
            reusableComponentList.Clear();
            orbitTag.GetAllComponents(reusableComponentList);
            if(!processorPrefabCache.TryGetValue(node.Name, out List<(ComponentProcessor,int)> processors)) {
                processors = new();
                foreach(ComponentProcessor processor in ComponentProcessors) {
                    orbitTag.AddComponentIndexes(processor, processors, reusableComponentList);
                }
                processorPrefabCache.Add(node.Name, processors);
            }
            foreach((ComponentProcessor processor, int index) in processors) {
                processor.Process(reusableComponentList[index], parameters);
            }
            //An attribute that none of this tag's processors has a setter for does nothing, usually it is a typo. Every tag and attribute pair is only checked once
            foreach(string attribute in parameters.Data.Keys) {
                if(attribute.Contains(':') || !checkedAttributes.Add((node.Name, attribute))) //xmlns:xsi and xsi:noNamespaceSchemaLocation are there for the schema
                    continue;
                bool known = false;
                foreach((ComponentProcessor processor, _) in processors)
                    known |= processor.HasAttribute(attribute);
                if(!known)
                    Debug.LogWarning($"Orbit: <{node.Name}> has no attribute '{attribute}', it is ignored (first seen with host '{parameters.RenderData.Host?.GetType().Name}')");
            }

            if(orbitTag.ParseChildren) {
                foreach(XmlNode childNode in node.ChildNodes)
                    RenderNode(childNode, orbitTag.ChildrenContainer, parameters.RenderData);
            }
            
            //Macros that parse with a new host at the root (AS_HOST, FOR_EACH) have the same root parent as the data above them, their root objects are added to that data as well so they still get destroyed when hot reloading
            //Each render data keeps a list of its own so that disabling the root objects of one FOR_EACH item does not disable the others
            for(OrbitRenderData data = parameters.RenderData; data != null && data.RootParent == parent; data = data.ParentRenderData) {
                data.RootObjects.Add(nodeGO);
            }
        }

        private void RenderMacroNode(Macro macro, GameObject parent, TagParameters parameters) {
            macro.Execute(parent, parameters);
        }

        public virtual GameObject CreatePrefab(string name, GameObject parent) {
            if(!Prefabs.TryGetValue(name, out GameObject prefab)) {
                prefab = Resources.Load<GameObject>($"{OrbitConfig.Config.PrefabLocation}/{name}");
                if(prefab == null) 
                    prefab = Resources.Load<GameObject>($"OrbitPrefabs/{name}");
                if(prefab == null)
                    throw new Exception($"Could not locate OrbitTag with name '{name}'");
                Prefabs.Add(name, prefab);
            }
            GameObject newObject = GameObject.Instantiate(prefab, parent.transform);
            return newObject;
        }

        public static void SetDefaultParser(OrbitParser parser) {
            OrbitParser.parser = parser;
        }
    }
}