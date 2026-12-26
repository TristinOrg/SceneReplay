using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Mesh renderer submission estimates and exact, reversible sharing of static geometry.</summary>
    public static class UnityModelBudget
    {
        private static readonly string[] Gates={"maxTriangles","maxVertices","maxDraws","maxUniqueBytes","maxMaterials"};

        private sealed class Geometry
        {
            internal readonly Mesh Mesh;
            internal readonly long Bytes,Triangles;
            internal readonly bool Eligible;
            internal readonly Hash128 Key;
            internal readonly List<Part> Users=new();
            internal bool Blocked;

            internal Geometry(Mesh mesh,ref long budget)
            {
                Mesh=mesh;
                if (mesh.subMeshCount>1024 || mesh.vertexCount>4000000)
                    throw new ArgumentException("shape.budget.limit: subdivide large meshes.");
                Eligible=mesh.blendShapeCount==0 && mesh.bindposeCount==0 && mesh.vertexCount>0 &&
                    !mesh.HasVertexAttribute(VertexAttribute.BlendWeight) && !mesh.HasVertexAttribute(VertexAttribute.BlendIndices);
                var hash=new Hash128();
                hash.Append(mesh.vertexCount);
                hash.Append(mesh.subMeshCount);
                hash.Append((int)mesh.indexFormat);
                hash.Append(mesh.GetVertexAttributes());
                for (int i=0;i<mesh.subMeshCount;i++)
                {
                    var descriptor=mesh.GetSubMesh(i);
                    if (descriptor.topology==MeshTopology.Triangles) Triangles+=descriptor.indexCount/3;
                    else Eligible=false;
                    hash.Append(ref descriptor);
                }
                // Read every packed stream, including colors, tangents, UV1..7 and non-readable imports.
                using var data=MeshUtility.AcquireReadOnlyMeshData(mesh);
                var view=data[0];
                for (int i=0;i<=view.vertexBufferCount;i++)
                {
                    var bytes=i==view.vertexBufferCount ? view.GetIndexData<byte>() : view.GetVertexData<byte>(i);
                    Bytes+=bytes.Length;
                    if ((budget-=bytes.Length)<0)
                        throw new ArgumentException("shape.budget.limit: narrow the audit to 256 MiB of unique geometry buffers.");
                    hash.Append(bytes.Length);
                    if (bytes.Length>0) hash.Append(bytes);
                }
                Key=hash;
                Eligible &= Triangles>0;
            }

            private static bool Equal(NativeArray<byte> a,NativeArray<byte> b)
            {
                if (a.Length!=b.Length) return false;
                for (int i=0;i<a.Length;i++) if (a[i]!=b[i]) return false;
                return true;
            }

            // Hashes only identify candidates. Equality must include the actual buffers and submesh ranges.
            internal bool Matches(Geometry other)
            {
                var a=Mesh;
                var b=other.Mesh;
                if (a==null || b==null || a.isReadable!=b.isReadable || a.vertexCount!=b.vertexCount ||
                    a.indexFormat!=b.indexFormat || a.subMeshCount!=b.subMeshCount || !a.bounds.Equals(b.bounds) ||
                    !a.GetVertexAttributes().SequenceEqual(b.GetVertexAttributes())) return false;
                for (int i=0;i<a.subMeshCount;i++)
                    if (!a.GetSubMesh(i).Equals(b.GetSubMesh(i))) return false;
                using var left=MeshUtility.AcquireReadOnlyMeshData(a);
                using var right=MeshUtility.AcquireReadOnlyMeshData(b);
                if (left[0].vertexBufferCount!=right[0].vertexBufferCount) return false;
                for (int i=0;i<left[0].vertexBufferCount;i++)
                    if (!Equal(left[0].GetVertexData<byte>(i),right[0].GetVertexData<byte>(i))) return false;
                return Equal(left[0].GetIndexData<byte>(),right[0].GetIndexData<byte>());
            }
        }

        private sealed class Part
        {
            internal readonly MeshFilter Filter;
            internal readonly MeshRenderer Renderer;
            internal readonly Material[] Materials;
            internal readonly MeshCollider[] Colliders;
            private readonly string[] physics;

            internal Part(MeshRenderer renderer)
            {
                Renderer=renderer;
                Filter=renderer.GetComponent<MeshFilter>();
                Materials=renderer.sharedMaterials;
                Colliders=renderer.GetComponents<MeshCollider>();
                physics=Colliders.Select(c=>EditorJsonUtility.ToJson(c)).ToArray();
            }

            internal bool Matches(Mesh mesh)
            {
                return Renderer!=null && Filter!=null && Filter.sharedMesh==mesh && !Renderer.isPartOfStaticBatch &&
                    Renderer.additionalVertexStreams==null && !Filter.TryGetComponent<UnitySurfaceBinding>(out _) &&
                    Materials.SequenceEqual(Renderer.sharedMaterials) && Colliders.SequenceEqual(Renderer.GetComponents<MeshCollider>()) &&
                    Colliders.All(c=>c!=null && c.sharedMesh==mesh) &&
                    Colliders.Select(c=>EditorJsonUtility.ToJson(c)).SequenceEqual(physics);
            }

            internal void Replace(Mesh mesh)
            {
                Undo.RegisterCompleteObjectUndo(Filter,"Share static mesh");
                Filter.sharedMesh=mesh;
                PrefabUtility.RecordPrefabInstancePropertyModifications(Filter);
                foreach (var collider in Colliders)
                {
                    Undo.RegisterCompleteObjectUndo(collider,"Share collision mesh");
                    collider.sharedMesh=mesh;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
                }
                if (Filter.sharedMesh!=mesh || Colliders.Any(c=>c.sharedMesh!=mesh) ||
                    !Materials.SequenceEqual(Renderer.sharedMaterials))
                    throw new InvalidOperationException("shape.budget.verify: unexpected renderer or collider change.");
            }
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityModelEdit.RequireScene(root);
            string action=(string)request?["action"]??"audit";
            if (action=="deduplicate") UnityEditPreview.Clear();
            if (request==null || action is not ("audit" or "deduplicate") ||
                request.Properties().Any(p=>p.Name is not ("mode" or "action" or "includeInactive") && !Gates.Contains(p.Name)) ||
                request["includeInactive"]!=null && request["includeInactive"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.budget.request: use audit or deduplicate with optional limits.");
            bool includeInactive=(bool?)request["includeInactive"]==true;
            var all=root.GetComponentsInChildren<Renderer>(true);
            if (all.Length>4096) throw new ArgumentException("shape.budget.limit: select at most 4096 renderers.");
            var meshes=new Dictionary<Mesh,Geometry>();
            var materials=new HashSet<Material>();
            var warnings=new JObject();
            void Warn(string name)=>warnings[name]=1+((int?)warnings[name]??0);
            long triangles=0,vertices=0,draws=0,slots=0,budget=256L*1024*1024;
            int renderers=0,skinned=0,skipped=0,shadowCasters=0;
            foreach (var renderer in all)
            {
                if (!includeInactive && (!renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff))
                { skipped++; continue; }
                if (renderer is not (MeshRenderer or SkinnedMeshRenderer)) { Warn("unsupportedRenderer"); continue; }
                var mesh=renderer is SkinnedMeshRenderer skin ? skin.sharedMesh :
                    renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh==null) { Warn("missingMesh"); continue; }
                if (!meshes.TryGetValue(mesh,out var info)) meshes.Add(mesh,info=new Geometry(mesh,ref budget));
                var current=renderer.sharedMaterials;
                slots+=current.Length;
                if (slots>65536) throw new ArgumentException("shape.budget.limit: too many material slots.");
                bool valid=current.Length==mesh.subMeshCount && current.All(m=>m!=null);
                if (!valid) Warn("materialSlots");
                foreach (var material in current) if (material!=null) materials.Add(material);
                triangles+=info.Triangles;
                vertices+=mesh.vertexCount;
                draws+=Math.Max(current.Length,mesh.subMeshCount);
                if (renderer.shadowCastingMode!=ShadowCastingMode.Off) shadowCasters++;
                renderers++;
                if (renderer is SkinnedMeshRenderer) { skinned++; info.Blocked=true; continue; }
                if (!valid || !info.Eligible) { info.Blocked=true; continue; }
                var part=new Part((MeshRenderer)renderer);
                if (!part.Matches(mesh) || info.Users.Count>0 && !part.Materials.SequenceEqual(info.Users[0].Materials))
                { Warn("protectedStatic"); info.Blocked=true; }
                info.Users.Add(part);
            }
            if (renderers==0) throw new ArgumentException("shape.budget.empty: no supported mesh renderers in scope.");
            var bytes=meshes.Values.Sum(m=>m.Bytes);
            var metrics=new JObject { ["triangles"]=triangles,["vertices"]=vertices,["draws"]=draws,
                ["uniqueBytes"]=bytes,["uniqueMeshes"]=meshes.Count,["materials"]=materials.Count,["renderers"]=renderers,
                ["skinnedRenderers"]=skinned,["shadowCasters"]=shadowCasters,["skippedInactive"]=skipped,["materialSlots"]=slots };
            var failures=new JArray();
            foreach (var gate in Gates)
            {
                if (request[gate]==null) continue;
                if (request[gate].Type!=JTokenType.Integer || !long.TryParse(request[gate].ToString(),out var limit) || limit<0)
                    throw new ArgumentException("shape.budget.range: use nonnegative integer budgets.");
                string key=char.ToLowerInvariant(gate[3])+gate.Substring(4);
                if ((long)metrics[key]>limit)
                    failures.Add(new JObject { ["metric"]=key,["limit"]=limit,["actual"]=metrics[key] });
            }

            (Hash128,string,Bounds,bool) GroupKey(Geometry item)
            {
                var key=item.Key;
                foreach (var material in item.Users[0].Materials) key.Append(material.GetInstanceID());
                return (key,AssetDatabase.GetAssetPath(item.Mesh),item.Mesh.bounds,item.Mesh.isReadable);
            }
            var pairs=new List<(Geometry Old,Geometry Shared)>();
            var changes=new JArray();
            foreach (var group in meshes.Values.Where(g=>!g.Blocked && g.Users.Count>0)
                .GroupBy(GroupKey))
            {
                var sources=new List<Geometry>();
                foreach (var g in group)
                {
                    // Do not make one source file depend on a different import or on an unsaved scene mesh.
                    var match=sources.FirstOrDefault(s=>g.Users[0].Materials.SequenceEqual(s.Users[0].Materials) &&
                        g.Matches(s));
                    if (match==null) { sources.Add(g); continue; }
                    pairs.Add((g,match));
                    foreach (var user in g.Users)
                        changes.Add(new JObject { ["focus"]="unity:"+user.Filter.transform.GetInstanceID(),
                            ["oldMesh"]=g.Mesh.GetInstanceID(),["sharedMesh"]=match.Mesh.GetInstanceID(),
                            ["colliders"]=user.Colliders.Length });
                }
            }
            long savings=pairs.Sum(p=>p.Old.Bytes);
            var report=new JObject { ["action"]=action,["metrics"]=metrics,["warnings"]=warnings,["failures"]=failures,
                ["passed"]=failures.Count==0,["duplicates"]=pairs.Count,["potentialBytes"]=savings,
                ["projectedUniqueBytes"]=bytes-savings,["projectedUniqueMeshes"]=meshes.Count-pairs.Count,
                ["basis"]="Mesh submissions before culling, LOD, batching and shader passes. Unique vertex and index buffers referenced in scope." };
            if (action=="audit" || pairs.Count==0) return report;
            var stamp=UnitySelectionStamp.Capture(root);
            int Apply()
            {
                UnityModelEdit.RequireScene(root);
                if (stamp!=UnitySelectionStamp.Capture(root) || pairs.Any(p=>!p.Old.Matches(p.Shared) ||
                    !p.Old.Users.All(u=>u.Matches(p.Old.Mesh)) || !p.Shared.Users.All(u=>u.Matches(p.Shared.Mesh))))
                    throw new InvalidOperationException("shape.budget.stale: a source mesh, material or collider changed.");
                UnityModelEdit.Commit(()=>
                {
                    foreach (var pair in pairs)
                        foreach (var user in pair.Old.Users) user.Replace(pair.Shared.Mesh);
                });
                return changes.Count;
            }
            report.Merge(JObject.Parse(UnityEditPreview.Stage(root,changes,0,Apply)));
            return report;
        }
    }
}
