using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Compiles only edited source parts and shares their replacement meshes with mirror bindings.</summary>
    public static class UnityGeometryEdit
    {
        private static readonly string[] Arrays = { "profile", "path", "profileSections", "profileCageSections" };

        /// <summary>Inspect one source with nodeId, or stage up to 64 source edits for scene-apply.</summary>
        public static string Run(GameObject root, string json)
        {
            UnityModelEdit.RequireScene(root);
            var request = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (request.Count == 2 && request["nodeId"]?.Type == JTokenType.String &&
                request["coordinates"] is JArray paths)
            {
                var data = Resolve(RequireModel(root), (string)request["nodeId"]);
                if (paths.Any(p => p.Type != JTokenType.String))
                    throw new ArgumentException("shape.geometry.coordinate: supply coordinate paths.");
                return Coordinates(JObject.Parse(data.Geometry), paths.Values<string>()).ToString(Formatting.None);
            }
            if (request.Count == 1 && request["nodeId"]?.Type == JTokenType.String)
            {
                var model = RequireModel(root);
                var part = Resolve(model, (string)request["nodeId"]);
                var cap = Capability(part.ShapeType);
                return new JObject
                {
                    ["sourceId"] = part.SourceId, ["geometry"] = JObject.Parse(part.Geometry),
                    ["parameters"] = JArray.FromObject(cap.Parameters.Select(p => new
                    {
                        name = p.Name, min = p.Minimum, max = p.Maximum, exclusiveMin = p.MinimumExclusive,
                        integer = p.WholeNumber, defaultValue = p.DefaultValue
                    }))
                }.ToString(Formatting.None);
            }
            UnityEditPreview.Clear();
            if (request["edits"] is not JArray edits || request.Properties().Any(p => p.Name != "edits" && p.Name != "fit"))
                throw new ArgumentException("shape.geometry.request: supply nodeId or edits.");
            var changes = new JArray();
            var plan = new Plan(root, edits, changes);
            if (request["fit"] != null)
            {
                if (request["fit"] is not JObject fit ||
                    fit.Properties().Any(p => p.Name != "anchor" && p.Name != "maxCorrection" && p.Name != "tolerance") ||
                    (fit["anchor"] != null && fit["anchor"].Type != JTokenType.String) ||
                    (fit["maxCorrection"] != null && !Numeric(fit["maxCorrection"])) ||
                    (fit["tolerance"] != null && !Numeric(fit["tolerance"])))
                    throw new ArgumentException("shape.geometry.fit: check anchor, tolerance and maxCorrection.");
                string assembly = UnityAssembly.Infer(root, (float?)fit["tolerance"] ?? 0.001f);
                return UnityAssembly.Solve(root, assembly, (string)fit["anchor"],
                    (float?)fit["maxCorrection"] ?? 1f, plan, changes);
            }
            return UnityEditPreview.Stage(root, changes, 0, () =>
            {
                plan.Check();
                UnityModelEdit.Commit(plan.Write);
                return plan.Count;
            });
        }

        /// <summary>Score alternative edits on virtual meshes and stage only the most faithful silhouette.</summary>
        public static JObject Compare(GameObject root,string json)
        {
            UnityEditPreview.Clear();
            var request = JObject.Parse(json);
            float floor = (float?)request["minSilhouetteIoU"] ?? 0;
            if (request["candidates"] is not JArray choices || choices.Count < 2 || choices.Count > 8 ||
                !float.IsFinite(floor) || floor < 0 || floor > 1)
                throw new ArgumentException("Supply 2–8 edit arrays and an optional minimum overlap in [0,1].");
            var rows = new JArray();
            int best = -1;
            float score = -1;
            for (int i=0;i<choices.Count;i++)
            {
                if (choices[i] is not JArray edits) throw new ArgumentException("Expected an edits array.");
                var plan = new Plan(root,edits,new JArray());
                var views = plan.CompareViews(root);
                float rank = (views.Min()+views.Average())*0.5f;
                rows.Add(new JObject { ["index"]=i, ["views"]=new JArray(views), ["score"]=rank });
                if (views.Min() >= floor && rank > score) { best = i; score = rank; }
            }
            var result = new JObject { ["selected"]=best, ["candidates"]=rows };
            if (best >= 0) result["preview"] = JObject.Parse(Run(root,new JObject { ["edits"]=choices[best] }.ToString()));
            return result;
        }

        private static UnityShapeModel RequireModel(GameObject root) => root.GetComponent<UnityShapeModel>() ??
            throw new ArgumentException("shape.geometry.model: select a generated model with geometry bindings.");

        internal static UnityPartSemantics Resolve(UnityShapeModel model, string id)
        {
            var target = UnityModelEdit.Resolve(model.gameObject, model, id);
            var data = model.EnumerateSemantics().FirstOrDefault(p => p.Key == target).Value;
            if (model.IsHybrid && data?.ShapeType == ShapeTypes.Group)
                throw new ArgumentException("shape.hybrid.protected: keep original geometry or edit a fitted node.");
            if (string.IsNullOrEmpty(data?.Geometry))
                throw new ArgumentException($"shape.geometry.missing: regenerate '{id}' with geometry bindings.");
            return data;
        }

        internal static ShapeCapability Capability(string type) => ShapeAutomationCatalogRegistry.GetProviders()
            .SelectMany(p => p.CreateCapabilities().Shapes).FirstOrDefault(c => c.Type == type) ??
            throw new ArgumentException($"shape.geometry.type: no catalog entry for '{type}'.");

        internal sealed class Plan
        {
            private readonly UnityShapeModel model;
            private readonly string graph;
            private readonly string[] inputs;
            private readonly List<Swap> swaps = new();
            internal int Count => swaps.Count;
            internal float[] CompareViews(GameObject root) =>
                new UnityReviewRender(root,256,true).Compare(ProjectedRender(root,256));

            internal UnityReviewRender ProjectedRender(GameObject root,int resolution)
            {
                var temporary = new List<Mesh>(swaps.Count);
                try
                {
                    var projected = swaps.ToDictionary(s => s.Target,s => s.Project(temporary));
                    if (projected.Keys.Any(t => !t.gameObject.activeInHierarchy || t.GetComponent<MeshRenderer>()?.enabled != true))
                        throw new ArgumentException("Compare visible parts only.");
                    return new UnityReviewRender(root,resolution,true,projected);
                }
                finally
                {
                    foreach (var mesh in temporary) UnityEngine.Object.DestroyImmediate(mesh);
                }
            }

            internal Dictionary<Transform, Bounds> ProjectedBounds() =>
                swaps.ToDictionary(s => s.Target, s => s.ProjectedBounds());

            internal Plan(GameObject root, JArray edits, JArray changes, bool replace = false, bool expanded = false)
            {
                model = RequireModel(root);
                graph = model.DependencyGraph;
                if (!string.IsNullOrEmpty(graph))
                    inputs = model.EnumerateSemantics().Select(p => p.Value.Geometry).ToArray();
                if (!expanded && !string.IsNullOrEmpty(graph))
                {
                    if (replace) throw new InvalidOperationException("Clear graph before restoring geometry history.");
                    edits = UnityParameterGraph.Expand(model,JArray.Parse(graph),edits,false);
                }
                if (edits.Count < 1 || edits.Count > 64) throw new ArgumentException("shape.geometry.limit: supply 1 to 64 edits.");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                long vertices = 0;
                foreach (var item in edits)
                {
                    if (item is not JObject edit || edit["nodeId"]?.Type != JTokenType.String || edit.Count < 2)
                        throw new ArgumentException("shape.geometry.edit: each edit needs nodeId and geometry inputs.");
                    var source = Resolve(model, (string)edit["nodeId"]);
                    if (!seen.Add(source.SourceId))
                        throw new ArgumentException("shape.geometry.duplicate: combine edits to mirrored instances.");
                    JObject before = JObject.Parse(source.Geometry);
                    JObject after = Recipe(before, edit, replace);
                    var node = after.ToObject<ShapeNode>();
                    node.Id = source.SourceId;
                    node.Name = source.SourceId;
                    Mesh mesh = Compile(node);
                    int start = swaps.Count;
                    foreach (var pair in model.EnumerateSemantics())
                    {
                        if (pair.Value.SourceId != source.SourceId) continue;
                        var swap = new Swap(pair.Key, pair.Value, mesh, after.ToString(Formatting.None));
                        vertices += Math.Max(mesh.vertexCount,swap.Layout.vertexCount);
                        if (vertices > 4000000) throw new ArgumentException("shape.limit.vertices: split this edit.");
                        swaps.Add(swap);
                    }
                    var layout = swaps[start].Layout;
                    var size = swaps[start].LocalBounds.size;
                    var coordinates = edit["coordinates"] as JObject;
                    var keys = coordinates?.Properties().Select(p => p.Name);
                    changes.Add(new JObject
                    {
                        ["sourceId"] = source.SourceId, ["instances"] = swaps.Count - start,
                        ["before"] = keys == null ? before : Coordinates(before, keys),
                        ["after"] = keys == null ? after : Coordinates(after, keys),
                        ["oldVertices"] = swaps[start].Old.vertexCount,
                        ["newVertices"] = layout.vertexCount,
                        ["triangles"] = Enumerable.Range(0,layout.subMeshCount).Sum(i=>(long)layout.GetIndexCount(i))/3,
                        ["localSize"] = new JArray(size.x,size.y,size.z)
                    });
                }
            }

            internal void Check()
            {
                if (model == null) throw new InvalidOperationException("shape.edit.conflict: missing model.");
                UnityModelEdit.RequireScene(model.gameObject);
                if (model.DependencyGraph != graph || inputs != null &&
                    !inputs.SequenceEqual(model.EnumerateSemantics().Select(p => p.Value.Geometry))) throw new InvalidOperationException("Graph changed after preview.");
                var current = model.EnumerateSemantics().ToDictionary(p => p.Key, p => p.Value);
                foreach (var swap in swaps) swap.Check(model, current);
            }

            internal void Write()
            {
                Undo.RegisterCompleteObjectUndo(model, "Edit procedural geometry");
                foreach (var swap in swaps) swap.Write();
                PrefabUtility.RecordPrefabInstancePropertyModifications(model);
            }
        }

        internal static JToken Coordinate(JObject geometry, string path)
        {
            string[] keys = path.Split('/');
            if (keys.Length < 4 || keys.Length > 6 || keys[0].Length != 0 || !Arrays.Contains(keys[1]))
                throw new ArgumentException($"shape.geometry.coordinate: invalid path '{path}'.");
            JToken value = geometry[keys[1]];
            for (int i = 2; i < keys.Length; i++)
            {
                string key = keys[i];
                if (value is JArray list && int.TryParse(key, out int index) && index >= 0 &&
                    index.ToString() == key && index < list.Count)
                    value = list[index];
                else if (value is JObject obj && obj[key] != null)
                    value = obj[key];
                else throw new ArgumentException($"shape.geometry.coordinate: unknown coordinate '{path}'.");
            }
            if (!Numeric(value)) throw new ArgumentException($"shape.geometry.coordinate: expected a number at '{path}'.");
            return value;
        }

        private static JObject Coordinates(JObject geometry, IEnumerable<string> paths)
        {
            var result = new JObject();
            foreach (string path in paths)
            {
                if (result.Count >= 64 || result[path] != null)
                    throw new ArgumentException("shape.geometry.coordinate: supply 1 to 64 distinct coordinates.");
                result[path] = Coordinate(geometry, path).DeepClone();
            }
            if (result.Count == 0) throw new ArgumentException("shape.geometry.coordinate: no coordinates supplied.");
            return result;
        }

        private static JObject Recipe(JObject before, JObject edit, bool replace)
        {
            string type = (string)(edit["type"] ?? before["type"]);
            var cap = Capability(type);
            if (type == ShapeTypes.Group) throw new ArgumentException("shape.geometry.type: choose a renderable type.");
            bool reset = replace || type != (string)before["type"];
            var result = reset ? new JObject { ["type"] = type, ["parameters"] = new JObject() } : (JObject)before.DeepClone();
            if (reset) foreach (string name in Arrays) result[name] = new JArray();
            foreach (var field in edit.Properties())
            {
                if (field.Name == "nodeId" || field.Name == "type") continue;
                if (field.Name == "coordinates" && field.Value is JObject points)
                {
                    if (edit.Count != 2 || points.Count == 0 || points.Count > 64 || replace)
                        throw new ArgumentException("shape.geometry.coordinate: edit 1 to 64 coordinates separately from topology.");
                    foreach (var entry in points.Properties())
                    {
                        if (!Numeric(entry.Value)) throw new ArgumentException("shape.geometry.coordinate: finite values required.");
                        Coordinate(result, entry.Name).Replace(new JValue((float)entry.Value));
                    }
                    continue;
                }
                if (field.Name == "parameters" && field.Value is JObject values)
                {
                    foreach (var entry in values.Properties())
                    {
                        var p = cap.Parameters.FirstOrDefault(x => x.Name == entry.Name);
                        if (p == null || !Numeric(entry.Value))
                            throw new ArgumentException($"shape.geometry.parameter: invalid '{entry.Name}' on '{type}'.");
                        float n = (float)entry.Value;
                        if (n < p.Minimum || n > p.Maximum || (p.MinimumExclusive && n == p.Minimum) ||
                            (p.WholeNumber && n != Math.Truncate(n)))
                            throw new ArgumentException($"shape.geometry.range: '{p.Name}' is outside its valid range.");
                        result["parameters"][entry.Name] = n;
                    }
                    continue;
                }
                if (!Arrays.Contains(field.Name) || field.Value is not JArray array)
                    throw new ArgumentException($"shape.geometry.field: unsupported '{field.Name}'.");
                result[field.Name] = array.DeepClone();
            }
            int[] minimum = { cap.MinimumProfilePoints, cap.MinimumPathPoints, cap.MinimumProfileSections, cap.MinimumProfileCageSections };
            for (int i = 0; i < Arrays.Length; i++)
            {
                var list = (JArray)result[Arrays[i]];
                if (list.Count < minimum[i] || (minimum[i] == 0 && list.Count != 0) || list.Count > 1024)
                    throw new ArgumentException($"shape.geometry.points: invalid {Arrays[i]} count for '{type}'.");
                foreach (var point in list)
                {
                    if (i < 2) ValidatePoint(point, i == 1);
                    else if (i == 2 && point is JObject section && section.Count == 3 && Numeric(section["z"]))
                    {
                        ValidatePoint(section["scale"], false);
                        ValidatePoint(section["offset"], false);
                    }
                    else if (i == 3 && point is JObject cage && cage.Count == 2 && Numeric(cage["z"]) &&
                             cage["profile"] is JArray ring && ring.Count >= 3 && ring.Count <= 1024)
                    {
                        foreach (var vertex in ring) ValidatePoint(vertex, false);
                    }
                    else throw new ArgumentException("shape.geometry.section: invalid profile section.");
                }
            }
            // Bound multiplicative expansion before allocating rings and triangles.
            int Parameter(string name, int fallback = 0) => (int?)result["parameters"][name] ?? fallback;
            int Count(string name) => ((JArray)result[name]).Count;
            long width = Count("profile");
            if (Count("profileCageSections") > 0)
                width = ((JArray)result["profileCageSections"][0]["profile"]).Count;
            width <<= Parameter("profileSmoothing");
            long rings = Math.Max(1, Count("path")) << Parameter("pathSmoothing");
            rings = Math.Max(rings, Count("profileSections") * (1 + Parameter("loftSubdivisions")));
            rings = Math.Max(rings, Count("profileCageSections") * (1 + Parameter("cageSubdivisions")));
            rings = Math.Max(rings, Parameter("radialSegments", 12));
            if (width > 4096 || width * rings > 250000)
                throw new ArgumentException("shape.geometry.limit: reduce point counts, smoothing or subdivisions.");
            return result;
        }

        private static bool Numeric(JToken value) => (value?.Type == JTokenType.Float || value?.Type == JTokenType.Integer)
            && !float.IsNaN((float)value) && !float.IsInfinity((float)value);

        private static void ValidatePoint(JToken point, bool spatial)
        {
            if (point is not JObject p || p.Count != (spatial ? 3 : 2) || !Numeric(p["x"]) ||
                !Numeric(p["y"]) || (spatial && !Numeric(p["z"])))
                throw new ArgumentException("shape.geometry.point: use finite coordinates of the correct dimension.");
        }

        private static Mesh Compile(ShapeNode node)
        {
            var definition = new ShapeDefinition("Geometry preview", node);
            new ShapeDefinitionValidator().Validate(definition);
            var compiler = ShapeAutomationCatalogRegistry.GetModelCompilers().FirstOrDefault(c => c.CanCompile(definition)) ??
                throw new ArgumentException("shape.geometry.compiler: no registered compiler.");
            var candidate = compiler.Compile(definition);
            try
            {
                var mesh = candidate.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null || mesh.vertexCount == 0 || mesh.subMeshCount != 1 ||
                    float.IsInfinity(mesh.bounds.size.sqrMagnitude) || float.IsNaN(mesh.bounds.size.sqrMagnitude))
                    throw new ArgumentException("shape.geometry.mesh: invalid generated mesh.");
                return mesh;
            }
            finally { UnityEngine.Object.DestroyImmediate(candidate); }
        }

        private sealed class Swap
        {
            private readonly MeshFilter filter;
            private readonly Mesh next;
            private readonly UnitySurfaceBinding surface;
            private readonly UnityPartSemantics data;
            private readonly string before, after;
            private readonly MeshCollider[] colliders;
            internal readonly Mesh Old;
            internal Transform Target => filter.transform;
            internal Mesh Layout => surface == null ? next : Old;
            internal Bounds LocalBounds { get; }

            internal Mesh Project(List<Mesh> temporary)
            {
                // Only mapped copies belong to this preview. Compiler meshes are shared.
                if (surface == null) return next;
                var copy = surface.Deform(Old,next);
                temporary.Add(copy);
                return copy;
            }

            internal Bounds ProjectedBounds()
            {
                var local = LocalBounds;
                var m = Target.localToWorldMatrix;
                var bounds = new Bounds(m.MultiplyPoint3x4(local.center), Vector3.zero);
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? local.min.x : local.max.x,
                        (i & 2) == 0 ? local.min.y : local.max.y, (i & 4) == 0 ? local.min.z : local.max.z);
                    bounds.Encapsulate(m.MultiplyPoint3x4(corner));
                }
                return bounds;
            }

            internal Swap(Transform target, UnityPartSemantics data, Mesh next, string after)
            {
                filter = target.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null)
                    throw new ArgumentException("shape.geometry.mesh: expected an existing MeshFilter.");
                Old = filter.sharedMesh;
                this.data = data;
                this.before = data.Geometry;
                this.after = after;
                this.next = next;
                surface = target.GetComponent<UnitySurfaceBinding>();
                if (surface != null)
                {
                    var recipe=JObject.Parse(after);
                    if (surface.UsesSweepSamples && UsesRightAxis(JObject.Parse(before))!=UsesRightAxis(recipe))
                        throw new InvalidOperationException("shape.surface.frame: the first spine segment would switch the sweep reference axis.");
                    if (surface.UsesRadialSamples)
                        surface.ValidateProfile((recipe["profile"] as JArray)?.Count ?? 0,
                            (int?)recipe["parameters"]?["openShell"]==1);
                    surface.ValidateSweep((recipe["profile"] as JArray)?.Count ?? 0,(recipe["path"] as JArray)?.Count ?? 0);
                    surface.Validate(Old,next,(string)recipe["type"]);
                }
                LocalBounds = surface == null ? next.bounds : surface.ProjectedBounds(next);
                colliders = target.GetComponents<MeshCollider>().Where(c => c.sharedMesh == Old).ToArray();
            }

            // Keep the initial reference frame from LowPolySweepMeshCache.CreateFrames.
            // Switching axes discontinuously rotates the preserved seam and flattened ends.
            private static bool UsesRightAxis(JObject geometry)
            {
                var path=geometry["path"];
                Vector3 Point(int i)=>new((float)path[i]["x"],(float)path[i]["y"],(float)path[i]["z"]);
                return Mathf.Abs((Point(1)-Point(0)).normalized.y)>=0.95f;
            }

            internal void Check(UnityShapeModel owner, Dictionary<Transform, UnityPartSemantics> current)
            {
                if (filter == null || Old == null || next == null || filter.sharedMesh != Old ||
                    !ReferenceEquals(surface,filter.GetComponent<UnitySurfaceBinding>()) ||
                    !filter.transform.IsChildOf(owner.transform) || !current.TryGetValue(filter.transform, out var now) ||
                    now != data || data.Geometry != before || colliders.Any(c => c == null || c.sharedMesh != Old))
                    throw new InvalidOperationException("shape.edit.conflict: geometry changed after preview.");
                if (surface!=null) surface.Validate(Old,next,(string)JObject.Parse(after)["type"]);
            }

            internal void Write()
            {
                var replacement = next;
                if (surface != null)
                {
                    replacement = surface.Deform(Old,next);
                    Undo.RegisterCreatedObjectUndo(replacement,"Preserve source UVs");
                }
                Undo.RegisterCompleteObjectUndo(filter, "Replace mesh");
                filter.sharedMesh = replacement;
                PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                foreach (var collider in colliders)
                {
                    Undo.RecordObject(collider, "Refresh mesh collider");
                    collider.sharedMesh = replacement;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
                }
                data.RecordGeometry(after);
            }
        }
    }
}
