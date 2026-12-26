using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Compile editable solids alongside lossless residual mesh buffers in an independent hierarchy.</summary>
    public static class UnityHybridRecovery
    {
        private sealed class Residual
        {
            internal MeshFilter Source;
            internal MeshRenderer Renderer;
            internal int[][] Slots;
            internal string Id;
        }

        internal static bool CanTransfer(ShapeNode node,UnityMeshRegions scan,UnityMeshRegions.Region part,bool sampledShell=false,bool sampledEnds=false)
        {
            var definition = new ShapeDefinition("Correspondence",node);
            var compiler = ShapeAutomationCatalogRegistry.GetModelCompilers().FirstOrDefault(c => c.CanCompile(definition));
            if (compiler == null) return false;
            var probe = compiler.Compile(definition);
            try { return UnitySurfaceTransfer.Attach(scan,part,probe.transform,node.Type,true,sampledShell,sampledEnds); }
            finally { Object.DestroyImmediate(probe); }
        }

        internal static bool Eligible(UnityMeshRegions scan,UnityMeshRegions.Region part,JObject row,ShapeNode node)
        {
            bool sampled=row["sampledShell"]!=null || row["sampledCage"]!=null;
            bool detailed=row["openShell"]!=null || row["requiresSurface"]!=null;
            bool accurate=row["max"]==null || row["max"].Type==JTokenType.Null ||
                ((float)row["max"]<=0.01f && (float)row["volumeError"]<=0.03f);
            bool colored=scan.Mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color);
            return accurate && node!=null &&
                (!colored || node.Profile.Count>0 || node.ProfileCageSections.Count>0) &&
                (!detailed || row["openShell"]!=null || CanTransfer(node,scan,part,sampled,row["capSamples"]!=null));
        }

        /// <summary>Reconstruct static meshes while preserving unfitted triangles, channels and material slots.</summary>
        public static JObject Create(GameObject root) => Create(root,false);

        internal static JObject Create(GameObject root,bool retainFeatures,bool radialEdit=false)
        {
            UnityModelEdit.RequireScene(root);
            if (UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() != null ||
                root.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                throw new ArgumentException("shape.hybrid.static: use a static scene hierarchy outside prefab mode.");
            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            if (filters.Length == 0 || filters.Length > 128)
                throw new ArgumentException("shape.hybrid.limit: select 1 to 128 static mesh filters.");
            var pending = new List<Residual>();
            var transfers = new List<(UnityMeshRegions scan,UnityMeshRegions.Region part,ShapeNode node,bool sampled,bool sampledEnds)>();
            var transforms = new Dictionary<string,Transform>();
            var rows = new JArray();
            int serial = 0, fitted = 0, kept = 0;
            ShapeNode Visit(Transform t)
            {
                if (serial >= 2048) throw new ArgumentException("Too many transforms.");
                string id = "m" + serial++;
                transforms.Add(id,t);
                var group = new ShapeNode(id,t.name,ShapeTypes.Group);
                group.Transform.Position = t.localPosition.ToForge();
                group.Transform.Scale = t.localScale.ToForge();
                group.Transform.EulerAngles = t.localEulerAngles.ToForge();
                if (t.TryGetComponent<MeshFilter>(out var filter)) Recover(group,filter);
                foreach (Transform child in t) group.Add(Visit(child));
                return group;
            }
            void Recover(ShapeNode group, MeshFilter filter)
            {
                var mesh = filter.sharedMesh;
                var renderer = filter.GetComponent<MeshRenderer>();
                if (mesh == null || renderer == null) throw new ArgumentException("Missing mesh or renderer on " + filter.name);
                var slots = renderer.sharedMaterials;
                var entry = new Residual { Source = filter, Renderer = renderer, Id = group.Id + ".raw" };
                void Preserve(string reason)
                {
                    group.Add(new ShapeNode(entry.Id,filter.name + " Original",ShapeTypes.Group));
                    pending.Add(entry);
                    rows.Add(new JObject { ["id"] = entry.Id, ["mode"] = "original", ["reason"] = reason });
                    kept++;
                }
                if (!renderer.enabled || mesh.blendShapeCount != 0 || mesh.vertexCount > 600000 ||
                    renderer.HasPropertyBlock() || slots.Length > mesh.subMeshCount)
                { Preserve("renderer or mesh layout"); return; }
                // A procedural extrusion may remove the source loops needed for a feature edit.
                if (retainFeatures) { Preserve("feature editing"); return; }
                UnityMeshRegions scan;
                try { scan = new UnityMeshRegions(filter,retainDegenerate:true); }
                catch (ArgumentException) { Preserve("unsupported topology"); return; }
                var candidates = new ShapeNode("candidates","Candidates",ShapeTypes.Group);
                var report = new JArray();
                UnityPrimitiveFit.Recover(scan,candidates,report,hybrid:true,radialEdit:radialEdit);
                var nodes = candidates.Children.ToDictionary(n => n.Id);
                var byId = report.ToDictionary(r => (string)r["id"]);
                var indices = Enumerable.Range(0,mesh.subMeshCount).Select(_ => new List<int>()).ToArray();
                int retained = 0;
                foreach (var part in scan.Parts)
                {
                    string id = group.Id + "." + part.Id;
                    var row = (JObject)byId[part.Id];
                    row["id"] = id;
                    bool sampled = row["sampledShell"]!=null || row["sampledCage"]!=null;
                    bool detailed = row["openShell"] != null || row["requiresSurface"] != null;
                    nodes.TryGetValue(part.Id,out var node);
                    if (Eligible(scan,part,row,node))
                    {
                        node.Id = id;
                        group.Add(node);
                        if (detailed)
                        {
                            row["surface"] = "source";
                            transfers.Add((scan,part,node,sampled,row["capSamples"]!=null));
                        }
                        row["mode"] = "parametric";
                        rows.Add(row);
                        fitted++;
                        continue;
                    }
                    row["mode"] = "original";
                    row["target"] = entry.Id;
                    row["reason"] = part.Degenerate ? part.Evidence : detailed ? "material or vertex attributes" : "fit or topology";
                    rows.Add(row);
                    foreach (var f in part.Faces)
                    {
                        indices[f.slot].Add(f.a); indices[f.slot].Add(f.b); indices[f.slot].Add(f.c);
                    }
                    retained++;
                }
                if (retained == 0) return;
                if (retained != scan.Parts.Count) entry.Slots = indices.Select(list => list.ToArray()).ToArray();
                group.Add(new ShapeNode(entry.Id,filter.name + " Original",ShapeTypes.Group));
                pending.Add(entry);
                kept += retained;
            }
            var definition = new ShapeDefinition("Hybrid",Visit(root.transform));
            var compiler = ShapeAutomationCatalogRegistry.GetModelCompilers().FirstOrDefault(c => c.CanCompile(definition))
                ?? throw new ArgumentException("Missing model compiler.");
            GameObject result = null;
            UnityModelEdit.Commit(() =>
            {
                result = compiler.Compile(definition);
                Undo.RegisterCreatedObjectUndo(result,"Create hybrid model");
                var model = result.GetComponent<UnityShapeModel>();
                if (pending.Count > 0) model.ProtectSourceGeometry();
                if (root.transform.parent != null)
                    Undo.SetTransformParent(result.transform,root.transform.parent,"Place hybrid");
                foreach (var pair in transforms)
                {
                    if (!model.TryGetTransform(pair.Key,out var t)) throw new InvalidOperationException("Missing group binding.");
                    var original = pair.Value;
                    t.localPosition = original.localPosition;
                    t.localRotation = original.localRotation;
                    t.localScale = original.localScale;
                    t.gameObject.SetActive(original.gameObject.activeSelf);
                }
                result.name = root.name + " Hybrid";
                foreach (var item in transfers)
                {
                    if (!model.TryGetTransform(item.node.Id,out var t) ||
                        !UnitySurfaceTransfer.Attach(item.scan,item.part,t,item.node.Type,
                            sampledShell:item.sampled,sampledEnds:item.sampledEnds))
                        throw new InvalidOperationException("Surface correspondence changed during reconstruction.");
                    model.ProtectSourceGeometry();
                }
                foreach (var item in pending)
                {
                    if (!model.TryGetTransform(item.Id,out var t)) throw new InvalidOperationException("Missing residual binding.");
                    var copy = Object.Instantiate(item.Source.sharedMesh);
                    copy.name = item.Id;
                    if (item.Slots != null)
                    {
                        var positions = copy.vertices;
                        var bounds = new Bounds(positions[item.Slots.First(a => a.Length > 0)[0]],Vector3.zero);
                        for (int i = 0; i < item.Slots.Length; i++)
                        {
                            copy.SetTriangles(item.Slots[i],i,false);
                            foreach (int index in item.Slots[i]) bounds.Encapsulate(positions[index]);
                        }
                        copy.bounds = bounds;
                    }
                    Undo.RegisterCreatedObjectUndo(copy,"Preserve source mesh");
                    Undo.AddComponent<MeshFilter>(t.gameObject).sharedMesh = copy;
                    var renderer = Undo.AddComponent<MeshRenderer>(t.gameObject);
                    renderer.sharedMaterials = item.Renderer.sharedMaterials;
                    renderer.enabled = item.Renderer.enabled;
                    var block = new MaterialPropertyBlock();
                    item.Renderer.GetPropertyBlock(block);
                    renderer.SetPropertyBlock(block);
                    for (int slot = 0; slot < item.Renderer.sharedMaterials.Length; slot++)
                    {
                        item.Renderer.GetPropertyBlock(block,slot);
                        if (!block.isEmpty) renderer.SetPropertyBlock(block,slot);
                    }
                }
                Selection.activeGameObject = result;
            });
            return new JObject { ["parametric"] = fitted, ["preserved"] = kept, ["parts"] = rows, ["name"] = result.name };
        }
    }
}
