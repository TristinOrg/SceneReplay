using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SceneReplay.Unity
{
    internal sealed class UnityGeometryOverrides
    {
        private readonly Dictionary<string, string> origins = new(StringComparer.Ordinal);

        internal ShapeDefinition Merge(UnityShapeModel current, ShapeDefinition incoming)
        {
            var edits = new Dictionary<string, UnityPartSemantics>(StringComparer.Ordinal);
            foreach (var pair in current.EnumerateSemantics())
                if (pair.Value.HasOverride) edits[pair.Value.SourceId] = pair.Value;
            if (edits.Count == 0) return incoming;

            var patch = new ShapePatchDocument();
            void Visit(ShapeNode node)
            {
                if (edits.TryGetValue(node.Id, out var data))
                {
                    edits.Remove(node.Id);
                    string original = UnityPartSemantics.Describe(node);
                    if (!JToken.DeepEquals(JToken.Parse(original), JToken.Parse(data.Geometry)))
                    {
                        if (!JToken.DeepEquals(JToken.Parse(original), JToken.Parse(data.Original)))
                            throw new UnityShapeGenerationException($"shape.edit.conflict: geometry changed on '{node.Id}'.");
                        origins.Add(node.Id, original);
                        patch.Operations.Add(new ShapePatchOperation
                        {
                            Kind = ShapePatchOperationKind.UpdateNode, NodeId = node.Id,
                            Update = JsonConvert.DeserializeObject<ShapeNodeUpdate>(data.Geometry)
                        });
                    }
                }
                foreach (var child in node.Children) Visit(child);
            }
            Visit(incoming.Root);
            if (edits.Count > 0)
                throw new UnityShapeGenerationException("shape.edit.target: a geometry override lost its source node.");
            return patch.Operations.Count == 0 ? incoming : new ShapePatchApplier().Apply(incoming, patch);
        }

        internal void Rebase(UnityShapeModel replacement)
        {
            if (origins.Count == 0) return;
            foreach (var pair in replacement.EnumerateSemantics())
                if (origins.TryGetValue(pair.Value.SourceId, out var original)) pair.Value.Rebase(original);
        }
    }
}
