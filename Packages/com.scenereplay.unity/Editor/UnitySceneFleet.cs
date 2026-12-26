using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Page a large hierarchy, then address an explicit, disjoint subset for group edits.</summary>
    public static class UnitySceneFleet
    {
        private static string Id(Transform target)=>"unity:"+target.GetInstanceID();

        private static int Integer(JObject obj,string name,int fallback,int min,int max)
        {
            var v=obj[name];
            if (v==null) return fallback;
            if (v.Type!=JTokenType.Integer || (double)v<min || (double)v>max)
                throw new ArgumentException("shape.scene.range: invalid "+name);
            return (int)v;
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityModelEdit.RequireScene(root);
            return (string)request["action"] switch
            {
                "inventory"=>Inventory(root,request),
                "layout"=>Layout(root,request),
                "bookmark"=>Bookmark(root,request),
                "resolve"=>ResolveBookmark(root,request),
                _=>throw new ArgumentException("shape.scene.action: use inventory, layout, bookmark or resolve.")
            };
        }

        // Compose local transforms without cancelling two large world-space positions.
        // Root translation and rotation move the assembly rigidly. Its scale still affects the part.
        private static Matrix4x4 Frame(Transform root, Transform part)
        {
            var matrix = Matrix4x4.identity;
            for (var t = part; t != root; t = t.parent)
                matrix = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * matrix;
            return Matrix4x4.Scale(root.localScale) * matrix;
        }

        private static JArray Basis(Matrix4x4 frame) => new JArray(
            UnityMeshRegions.Vec(frame.GetColumn(0)), UnityMeshRegions.Vec(frame.GetColumn(1)),
            UnityMeshRegions.Vec(frame.GetColumn(2)));

        private static bool SameBasis(Matrix4x4 frame, JArray basis)
        {
            for (int i = 0; i < 3; i++)
            {
                var expected = UnityMeshEdit.Vector(basis[i]);
                Vector3 actual = frame.GetColumn(i);
                if (!((actual - expected).magnitude <= expected.magnitude * 1e-6f)) return false;
            }
            return true;
        }

        // The bookmark is caller-held evidence, never a write ticket. Names only help with manual review.
        private static JObject Bookmark(GameObject root,JObject request)
        {
            UnityMeshEdit.Fields(request,"action","nodeId");
            if (request["nodeId"]?.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)request["nodeId"]))
                throw new ArgumentException("shape.scene.bookmark: supply a current inventory ID.");
            if (string.IsNullOrEmpty(root.scene.path) || root.scene.isDirty)
                throw new InvalidOperationException("shape.scene.save: save the scene before bookmarking a part.");
            var part=UnityModelEdit.Resolve(root,root.GetComponent<UnityShapeModel>(),(string)request["nodeId"]);
            var mesh=part.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh==null) throw new ArgumentException("shape.scene.bookmark: choose a static mesh.");
            var frame=Frame(root.transform,part);
            var locator=new JObject {
                ["version"]=2,["root"]=GlobalObjectId.GetGlobalObjectIdSlow(root.transform).ToString(),
                ["part"]=GlobalObjectId.GetGlobalObjectIdSlow(part).ToString(),["name"]=part.name,
                ["geometry"]=UnitySelectionStamp.MeshContent(mesh),
                ["collision"]=UnitySelectionStamp.CollisionContent(part),
                ["basis"]=Basis(frame),
                ["position"]=UnityMeshRegions.Vec(frame.GetColumn(3))
            };
            return new JObject { ["bookmark"]=locator };
        }

        private static JObject ResolveBookmark(GameObject root,JObject request)
        {
            UnityMeshEdit.Fields(request,"action","bookmark");
            var bookmark=request["bookmark"] as JObject;
            UnityMeshEdit.Fields(bookmark,"version","root","part","name","geometry","position","basis","collision");
            if (bookmark["version"]?.Type!=JTokenType.Integer || (double)bookmark["version"] is not (1 or 2) ||
                ((int)bookmark["version"]==2 && (bookmark["basis"] is not JArray { Count: 3 } ||
                    bookmark["collision"]?.Type!=JTokenType.String)) ||
                new[]{"root","part","name","geometry"}.Any(k=>bookmark[k]?.Type!=JTokenType.String) ||
                !GlobalObjectId.TryParse((string)bookmark["root"],out var origin) ||
                !GlobalObjectId.TryParse((string)bookmark["part"],out var id) ||
                origin.identifierType!=2 || id.identifierType!=2 || !id.assetGUID.Equals(origin.assetGUID))
                throw new ArgumentException("shape.scene.bookmark: expected a valid scene bookmark.");
            var position=UnityMeshEdit.Vector(bookmark["position"]);

            JObject Refuse(string reason)
            {
                string name=(string)bookmark["name"];
                var hints=Inventory(root,new JObject { ["name"]=name.Substring(0,Math.Min(128,name.Length)),
                    ["kind"]="static",["limit"]=8 });
                return new JObject { ["resolved"]=false,["reason"]=reason,
                    ["candidates"]=hints["rows"],["matched"]=hints["matched"] };
            }

            if (!origin.Equals(GlobalObjectId.GetGlobalObjectIdSlow(root.transform))) return Refuse("root");
            // V1 recorded neither the basis nor the collision volume. Never infer those retroactively.
            if ((int)bookmark["version"]==1) return Refuse("legacy");
            var target=GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Transform;
            if (target==null || !target.IsChildOf(root.transform) ||
                !id.Equals(GlobalObjectId.GetGlobalObjectIdSlow(target))) return Refuse("missing");
            var mesh=target.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh==null || UnitySelectionStamp.MeshContent(mesh)!=(string)bookmark["geometry"]) return Refuse("geometry");
            var frame=Frame(root.transform,target);
            if ((Vector3)frame.GetColumn(3)!=position || !SameBasis(frame,(JArray)bookmark["basis"]))
                return Refuse("pose");
            if (UnitySelectionStamp.CollisionContent(target)!=(string)bookmark["collision"])
                return Refuse("collision");
            string node=root.TryGetComponent<UnityShapeModel>(out var model) && model.TryGetNodeId(target,out var binding)
                ? binding : Id(target);
            return new JObject { ["resolved"]=true,["nodeId"]=node,["name"]=target.name,
                ["renamed"]=target.name!=(string)bookmark["name"],["position"]=UnityMeshRegions.Vec(target.position) };
        }

        private static JObject Inventory(GameObject root,JObject request)
        {
            UnityMeshEdit.Fields(request,"action","name","role","kind","offset","limit","revision");
            int offset=Integer(request,"offset",0,0,50000), limit=Integer(request,"limit",50,1,200);
            foreach (var field in new[]{"name","role","kind","revision"})
                if (request[field]!=null && (request[field].Type!=JTokenType.String || ((string)request[field]).Length>128))
                    throw new ArgumentException("shape.scene.filter: invalid "+field);
            string name=(string)request["name"],role=(string)request["role"],kind=(string)request["kind"];
            if (kind is not (null or "static" or "skin" or "group"))
                throw new ArgumentException("shape.scene.filter: invalid kind.");
            var rows=new JArray();
            var revision=new Hash128();
            revision.Append(name??"");
            revision.Append(role??"");
            revision.Append(kind??"");
            var stack=new Stack<Transform>();
            stack.Push(root.transform);
            int matched=0,visited=0;
            long triangles=0;
            var totals=new Dictionary<string,int>();
            var meta=root.GetComponent<UnityShapeModel>()?.EnumerateSemantics().ToDictionary(x=>x.Key,x=>x.Value);
            while (stack.Count>0)
            {
                var node=stack.Pop();
                if (++visited+node.childCount+stack.Count>50000)
                    throw new ArgumentException("shape.scene.limit: select up to 50000 transforms.");
                for (int i=node.childCount-1;i>=0;i--) stack.Push(node.GetChild(i));
                if (name!=null && node.name.IndexOf(name,StringComparison.OrdinalIgnoreCase)<0) continue;
                var skin=node.GetComponent<SkinnedMeshRenderer>();
                var filter=node.GetComponent<MeshFilter>();
                var mesh=skin!=null?skin.sharedMesh:filter!=null?filter.sharedMesh:null;
                string type=skin!=null?"skin":mesh!=null?"static":"group";
                if (kind!=null && type!=kind) continue;
                UnityPartSemantics semantics=null;
                meta?.TryGetValue(node,out semantics);
                var match=UnityPartRecognition.Identify(node,semantics);
                if (role!=null && role!=match.Role) continue;
                long faces=0;
                if (mesh!=null)
                    for (int s=0;s<mesh.subMeshCount;s++)
                        if (mesh.GetTopology(s)==MeshTopology.Triangles) faces+=mesh.GetIndexCount(s)/3;
                var matrix=node.localToWorldMatrix;
                revision.Append(node.GetInstanceID());
                revision.Append(node.parent==null?0:node.parent.GetInstanceID());
                revision.Append(node.name);
                revision.Append(match.Role);
                revision.Append(type);
                revision.Append(ref faces);
                revision.Append(ref matrix);
                revision.Append(node.gameObject.activeInHierarchy?1:0);
                triangles+=faces;
                totals.TryGetValue(type,out int number);
                totals[type]=number+1;
                if (matched++<offset || rows.Count>=limit) continue;
                rows.Add(new JObject { ["id"]=Id(node),["parent"]=node==root.transform?null:Id(node.parent),
                    ["name"]=node.name,["kind"]=type,["role"]=match.Role,["evidence"]=match.Evidence,
                    ["active"]=node.gameObject.activeInHierarchy,["triangles"]=faces,
                    ["position"]=UnityMeshRegions.Vec(node.position) });
            }
            if (request["revision"]!=null && (string)request["revision"]!=revision.ToString())
                throw new InvalidOperationException("shape.scene.changed: restart paging with the current hierarchy.");
            return new JObject { ["matched"]=matched,["visited"]=visited,["counts"]=JObject.FromObject(totals),
                ["triangles"]=triangles,["revision"]=revision.ToString(),["rows"]=rows,
                ["next"]=offset+rows.Count<matched?new JValue(offset+rows.Count):JValue.CreateNull() };
        }

        // Clothing renderers can live on siblings of the bones they reference.
        internal static void RequireStatic(GameObject root,IEnumerable<Transform> targets)
        {
            var selected=targets.ToHashSet();
            void Check(Transform t)
            {
                for (;t!=null;t=t.parent)
                    if (selected.Contains(t))
                        throw new ArgumentException("shape.scene.skin: use character editing for bound transforms.");
            }
            foreach (var tree in root.scene.GetRootGameObjects())
            foreach (var skin in tree.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Check(skin.transform);
                Check(skin.rootBone);
                foreach (var bone in skin.bones) Check(bone);
            }
        }

        private static Bounds Measure(Transform part)
        {
            if (part.GetComponentInParent<SkinnedMeshRenderer>()!=null)
                throw new ArgumentException("shape.scene.skin: use a static part.");
            var surfaces=part.GetComponentsInChildren<Renderer>().Where(r=>r.enabled).ToArray();
            if (surfaces.Length==0 || surfaces.Any(r=>r is not MeshRenderer ||
                !r.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh==null || filter.sharedMesh.vertexCount==0))
                throw new ArgumentException("shape.scene.layout: expected visible static meshes.");
            var box=surfaces[0].bounds;
            foreach (var s in surfaces) box.Encapsulate(s.bounds);
            if (!float.IsFinite(box.center.sqrMagnitude+box.size.sqrMagnitude))
                throw new ArgumentException("shape.scene.layout: invalid bounds.");
            return box;
        }

        private static JObject Layout(GameObject root,JObject request)
        {
            UnityEditPreview.Clear();
            UnityMeshEdit.Fields(request,"action","ids","axis","gap","maxDistance");
            int axis=(string)request["axis"] switch { "x"=>0,"y"=>1,"z"=>2,_=>-1 };
            if (axis<0 || request["ids"] is not JArray ids || ids.Count is <2 or >128 || ids.Any(i=>i.Type!=JTokenType.String))
                throw new ArgumentException("shape.scene.layout: use axis x/y/z and 2 to 128 disjoint transform IDs.");
            var model=root.GetComponent<UnityShapeModel>();
            var parts=ids.Select(id=>UnityModelEdit.Resolve(root,model,(string)id)).ToArray();
            if (parts.Distinct().Count()!=parts.Length || parts.Any(p=>parts.Any(q=>q!=p && p.IsChildOf(q))))
                throw new ArgumentException("shape.scene.overlap: expected independent targets.");
            float gap=UnityMeshEdit.Number(request["gap"],0,10000);
            float limit=request["maxDistance"]==null?100:UnityMeshEdit.Number(request["maxDistance"],0,100000);
            RequireStatic(root,parts);
            var boxes=parts.Select(Measure).ToArray();
            var stamps=parts.Select(p=>UnitySelectionStamp.Capture(p.gameObject)).ToArray();
            var next=parts.Select(p=>p.position).ToArray();
            float edge=boxes[0].max[axis];
            var changes=new JArray();
            for (int i=1;i<parts.Length;i++)
            {
                float shift=edge+gap-boxes[i].min[axis];
                if (Mathf.Abs(shift)>limit) throw new ArgumentException("shape.scene.travel: layout exceeds maxDistance.");
                next[i][axis]+=shift;
                changes.Add(new JObject { ["id"]=Id(parts[i]),["offset"]=shift,["to"]=UnityMeshRegions.Vec(next[i]) });
                edge=boxes[i].max[axis]+shift;
            }
            return JObject.Parse(UnityEditPreview.Stage(root,changes,parts.Length-1,()=>
            {
                UnityModelEdit.RequireScene(root);
                RequireStatic(root,parts);
                for (int i=0;i<parts.Length;i++)
                    if (parts[i]==null || !parts[i].IsChildOf(root.transform) ||
                        stamps[i]!=UnitySelectionStamp.Capture(parts[i].gameObject) || !boxes[i].Equals(Measure(parts[i])))
                        throw new InvalidOperationException("shape.scene.stale: layout source changed.");
                UnityModelEdit.Commit(()=>
                {
                    float end=boxes[0].max[axis];
                    for (int i=1;i<parts.Length;i++)
                    {
                        Undo.RecordObject(parts[i],"Arrange scene assets");
                        parts[i].position=next[i];
                        PrefabUtility.RecordPrefabInstancePropertyModifications(parts[i]);
                        var current=Measure(parts[i]);
                        if (Mathf.Abs(current.min[axis]-end-gap)>1e-4f)
                            throw new InvalidOperationException("shape.scene.layout: requested gap could not be verified.");
                        end=current.max[axis];
                    }
                });
                return parts.Length-1;
            }));
        }
    }
}
