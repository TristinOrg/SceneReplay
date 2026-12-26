using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Rank roles for individual source islands using structural evidence and the hybrid fitter.</summary>
    public static class UnitySemanticScan
    {
        private sealed class Evidence
        {
            internal float Score;
            internal readonly List<string> Reasons=new();
        }

        private sealed class Item
        {
            internal Bounds Box;
            internal bool Excluded;
            internal string Id;
            internal readonly JObject Row=new();
            private readonly Dictionary<string,Evidence> roles=new();
            private readonly SortedSet<string> related=new(StringComparer.Ordinal);

            internal void Add(string role,float confidence,string reason,string neighbor=null)
            {
                if (role=="unknown") return;
                if (!roles.TryGetValue(role,out var e)) roles.Add(role,e=new Evidence());
                if (!e.Reasons.Contains(reason))
                {
                    e.Score=Mathf.Max(e.Score,confidence)+0.2f*Mathf.Min(e.Score,confidence)*(1-Mathf.Max(e.Score,confidence));
                    e.Reasons.Add(reason);
                }
                if (neighbor!=null) related.Add(neighbor);
            }

            internal JObject Finish()
            {
                var active=roles.OrderByDescending(p=>p.Value.Score).ThenBy(p=>p.Key,StringComparer.Ordinal).Take(4).ToArray();
                Row["candidates"]=new JArray(active.Select(p=>new JObject { ["role"]=p.Key,
                    ["confidence"]=Math.Round(p.Value.Score,3),["evidence"]=new JArray(p.Value.Reasons) }));
                bool ambiguous=active.Length>1 && active[0].Value.Score-active[1].Value.Score<0.05f;
                Row["role"]=active.Length==0 || ambiguous?"unknown":active[0].Key;
                Row["confidence"]=active.Length==0 || ambiguous?0:Math.Round(active[0].Value.Score,3);
                Row["ambiguous"]=ambiguous;
                Row["related"]=new JArray(related.Take(12));
                return Row;
            }
        }

        private static void Infer(IReadOnlyList<Item> items)
        {
            // Evaluate contacts across renderer boundaries, in the selection's common local frame.
            foreach (var top in items)
            {
                var plate=top.Box;
                if (plate.size.y>=0.32f*Mathf.Min(plate.size.x,plate.size.z)) continue;
                float eps=0.025f*Mathf.Min(plate.size.x,plate.size.z);
                var posts=items.Where(p=>p.Box.size.y>2.5f*Mathf.Max(p.Box.size.x,p.Box.size.z) &&
                    Mathf.Abs(p.Box.max.y-plate.min.y)<eps &&
                    Mathf.Abs(p.Box.center.x-plate.center.x)<=plate.extents.x &&
                    Mathf.Abs(p.Box.center.z-plate.center.z)<=plate.extents.z).ToArray();
                if (posts.Length<2) continue;
                foreach (var post in posts)
                {
                    post.Add("structure.support",0.75f,"upper end meets underside of spanning panel",top.Id);
                    top.Add("structure.deck",0.74f,"panel bounds meet multiple vertical supports",post.Id);
                }
            }
        }

        private static Item Describe(UnityMeshRegions scan,UnityMeshRegions.Region p,JObject fit,
            ShapeNode node,string prefix,string focus,Matrix4x4 matrix,UnityPartRecognition.Match name,string layout)
        {
            var box=new Bounds(matrix.MultiplyPoint3x4(scan.Points[p.Vertices[0]]),Vector3.zero);
            foreach (int v in p.Vertices) box.Encapsulate(matrix.MultiplyPoint3x4(scan.Points[v]));
            var item=new Item { Box=box,Id=prefix+"."+p.Id };
            var row=item.Row;
            row["id"]=item.Id;
            row["region"]=p.Id;
            row["focus"]=focus;
            row["mesh"]=prefix;
            row["name"]=scan.Filter.name;
            row["triangles"]=p.Faces.Count;
            row["slots"]=new JArray(p.Faces.Select(f=>f.slot).Distinct().OrderBy(i=>i));
            row["center"]=UnityMeshRegions.Vec(box.center);
            row["size"]=UnityMeshRegions.Vec(box.size);
            if (p.Degenerate)
            {
                item.Excluded=true;
                row["route"]="original";
                row["residualId"]=prefix+".raw";
                row["reason"]=p.Evidence;
                return item;
            }
            item.Add(p.Role,p.Score,p.Evidence);
            // A merged parent name is weak evidence and cannot override a well-supported structural role.
            float prior=name.Evidence=="override"?1:scan.Parts.Count>1?0.27f:0.7f;
            item.Add(name.Role,prior,"renderer "+name.Evidence);
            bool fitted=layout==null && UnityHybridRecovery.Eligible(scan,p,fit,node);
            if (fit!=null)
            {
                row["closed"]=fit["closed"];
                row["decision"]=fit["decision"];
                var rejected=fit["candidates"]?.Where(c=>c["reason"]!=null);
                if (rejected!=null) row["rejections"]=new JArray(rejected.Select(c=>c["reason"]).Distinct().Take(3));
            }
            row["route"]=fitted?"parametric":"original";
            if (fitted)
            {
                row["nodeId"]=item.Id;
                row["type"]=node.Type;
                row["controls"]=new JArray(node.Parameters.Keys.OrderBy(k=>k,StringComparer.Ordinal));
                if (node.Profile.Count>0) row["profilePoints"]=node.Profile.Count;
                if (node.Path.Count>0) row["pathPoints"]=node.Path.Count;
                if (node.ProfileCageSections.Count>0) row["sections"]=node.ProfileCageSections.Count;
                if (fit["measuredSweep"]!=null)
                    item.Add("geometry.tube",0.91f,"transported sections verified along spine");
                else if (fit["shaft"]!=null)
                    item.Add("mechanical.shaft",0.86f,"aligned circular sections on an elongated axis");
                else if (node.Type=="lowpoly/lathe-profile" || node.Type=="lowpoly/cylinder")
                    item.Add("geometry.revolved",0.72f,"axial reconstruction passed correspondence or fit checks");
                else if (node.Type=="lowpoly/profile-cage" || node.Type=="lowpoly/extruded-profile")
                    item.Add("geometry.sectioned",0.68f,"verified aligned cross sections");
                else item.Add("geometry."+node.Type.Substring(node.Type.LastIndexOf('/')+1),0.56f,"primitive fit");
            }
            else
            {
                row["residualId"]=prefix+".raw";
                row["reason"]=layout ?? ((bool?)fit["accepted"]==true ? "precision or surface layout" :
                    (string)fit["decision"] ?? "no compatible fit");
            }
            return item;
        }

        /// <summary>Inspect a scene root or static FBX directly. Hybrid IDs use the same preorder as reconstruction.</summary>
        public static JObject Run(GameObject root,JObject request)
        {
            if (root==null || request==null || request.Properties().Any(p=>p.Name is not ("mode" or "focus" or "maxParts" or "offset")) ||
                request["focus"]!=null && (request["focus"].Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)request["focus"])))
                throw new ArgumentException("shape.semantics.request: select a static root and optional focus.");
            int Read(string key,int fallback,int min,int max)
            {
                if (request[key]==null) return fallback;
                if (request[key].Type!=JTokenType.Integer || (double)request[key]<min || (double)request[key]>max)
                    throw new ArgumentException("shape.semantics.range: "+key);
                return (int)request[key];
            }
            int limit=Read("maxParts",64,1,256), offset=Read("offset",0,0,4096);
            bool asset=EditorUtility.IsPersistent(root);
            if (!asset) UnityModelEdit.RequireScene(root);
            if (root.GetComponentInChildren<SkinnedMeshRenderer>(true)!=null)
                throw new ArgumentException("shape.semantics.skinned: analyze character or select a static subtree.");
            var all=root.GetComponentsInChildren<Transform>(true);
            if (all.Length>2048 || root.GetComponentsInChildren<MeshFilter>(true).Length>128)
                throw new ArgumentException("shape.semantics.limit: select at most 128 meshes and 2048 transforms.");
            var model=root.GetComponent<UnityShapeModel>();
            var meta=model?.EnumerateSemantics().ToDictionary(p=>p.Key,p=>p.Value);
            var rows=new List<Item>();
            var skipped=new JArray();
            string requested=(string)request["focus"];
            bool found=false;
            long triangles=0;
            for (int i=0;i<all.Length;i++)
            {
                var t=all[i];
                if (!t.TryGetComponent<MeshFilter>(out var filter)) continue;
                string prefix="m"+i;
                string focus=model!=null && model.TryGetNodeId(t,out var id)?id:asset?prefix:"unity:"+t.GetInstanceID();
                bool whole=requested==null || requested==prefix || requested==focus;
                if (!whole && !requested.StartsWith(prefix+".r",StringComparison.Ordinal)) continue;
                var mesh=filter.sharedMesh;
                var renderer=t.GetComponent<MeshRenderer>();
                UnityMeshRegions scan=null;
                string error=null;
                if (mesh==null || renderer==null) error="missing mesh or renderer";
                else
                {
                    for (int slot=0;slot<mesh.subMeshCount;slot++) triangles+=mesh.GetIndexCount(slot)/3;
                    if (triangles>600000) throw new ArgumentException("shape.semantics.limit: narrow by mesh focus.");
                    try { scan=new UnityMeshRegions(filter,retainDegenerate:true); }
                    catch (ArgumentException ex) { error=ex.Message; }
                }
                if (scan==null)
                {
                    skipped.Add(new JObject { ["mesh"]=prefix,["focus"]=focus,["reason"]=error });
                    found|=whole;
                    continue;
                }
                string layout=!renderer.enabled || renderer.HasPropertyBlock() || renderer.sharedMaterials.Length>mesh.subMeshCount
                    ?"renderer or mesh layout":null;
                var group=new ShapeNode("scan","Scan",ShapeTypes.Group);
                var report=new JArray();
                if (layout==null) UnityPrimitiveFit.Recover(scan,group,report,hybrid:true);
                var nodes=group.Children.ToDictionary(n=>n.Id);
                UnityPartSemantics metadata=null;
                meta?.TryGetValue(t,out metadata);
                var name=UnityPartRecognition.Identify(t,metadata);
                var matrix=root.transform.worldToLocalMatrix*t.localToWorldMatrix;
                for (int j=0;j<scan.Parts.Count;j++)
                {
                    var p=scan.Parts[j];
                    if (!whole && prefix+"."+p.Id!=requested) continue;
                    if (rows.Count>=4096) throw new ArgumentException("shape.semantics.limit: too many regions. Narrow by focus.");
                    found=true;
                    nodes.TryGetValue(p.Id,out var node);
                    rows.Add(Describe(scan,p,layout==null?(JObject)report[j]:null,node,prefix,focus,matrix,name,layout));
                }
            }
            if (!found) throw new ArgumentException("shape.semantics.focus: no matching static mesh or region.");
            Infer(rows.Where(r=>!r.Excluded).ToArray());
            var selected=rows.Skip(offset).Take(limit).Select(item=>item.Finish()).ToArray();
            return new JObject { ["mode"]="semantics",["asset"]=asset,["space"]="rootLocal",
                ["total"]=rows.Count,["offset"]=offset,["truncated"]=offset+selected.Length<rows.Count,
                ["parts"]=new JArray(selected),["skipped"]=skipped,
                ["candidateTriangles"]=rows.Where(item=>(string)item.Row["route"]=="parametric").Sum(item=>(int)item.Row["triangles"]),
                ["retainedTriangles"]=rows.Where(item=>(string)item.Row["route"]=="original").Sum(item=>(int)item.Row["triangles"]) };
        }
    }
}
