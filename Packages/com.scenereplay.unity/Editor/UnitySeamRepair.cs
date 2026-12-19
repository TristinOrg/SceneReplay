using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Stitch coincident open edges to a fixed static part without merging material or UV islands.</summary>
    public static class UnitySeamRepair
    {
        private sealed class Surface
        {
            internal readonly UnityMeshRegions Scan;
            internal readonly Matrix4x4 World;
            internal readonly Vector3[] Normals;
            internal readonly int[] Indices;
            internal readonly Dictionary<(int,int),int> Edges = new();
            internal readonly Dictionary<int,List<int>> Copies = new();

            internal Surface(GameObject root,string id)
            {
                Scan = new UnityMeshRegions(root,id);
                World = Scan.Filter.transform.localToWorldMatrix;
                if (!float.IsFinite(World.determinant) || Mathf.Abs(World.determinant)<1e-10f)
                    throw new ArgumentException("Invalid seam transform.");
                Normals = Scan.Mesh.normals;
                Indices = Scan.Mesh.triangles;
                // Residual meshes can retain unused vertices from the reconstructed part.
                var welded = new Dictionary<Vector3,int>();
                var ids = new int[Scan.Points.Length];
                foreach (int i in Indices.Distinct())
                {
                    if (!welded.TryGetValue(Scan.Points[i],out int key))
                    {
                        welded.Add(Scan.Points[i],key=i);
                        Copies.Add(key,new List<int>());
                    }
                    Copies[key].Add(i);
                    ids[i] = key;
                }
                for (int i=0;i<Indices.Length;i+=3)
                for (int j=0;j<3;j++)
                {
                    int a = ids[Indices[i+j]], b = ids[Indices[i+(j+1)%3]];
                    var edge = Key(a,b);
                    Edges.TryGetValue(edge,out int count);
                    if (count>=2) throw new ArgumentException("Non-manifold seam. Separate touching solids first.");
                    Edges[edge] = count+1;
                }
            }

            internal Vector3 Point(int i) => World.MultiplyPoint3x4(Scan.Points[i]);

            internal void Verify(GameObject root,string id,bool smooth)
            {
                var filter = Scan.Filter;
                if (filter==null || Scan.Mesh==null || filter.sharedMesh!=Scan.Mesh ||
                    UnityModelEdit.Resolve(root,root.GetComponent<UnityShapeModel>(),id)!=filter.transform ||
                    !filter.transform.localToWorldMatrix.Equals(World) || !Scan.Points.SequenceEqual(Scan.Mesh.vertices) ||
                    !Indices.SequenceEqual(Scan.Mesh.triangles) || (smooth && !Normals.SequenceEqual(Scan.Mesh.normals)))
                    throw new InvalidOperationException("Seam geometry changed. Preview again.");
            }
        }

        private static (int,int) Key(int i,int j) => i<j ? (i,j) : (j,i);

        /// <summary>Only snap a boundary edge when both endpoints have unique counterparts joined by an anchor edge.</summary>
        public static JObject Preview(GameObject root,string json)
        {
            UnityModelEdit.RequireScene(root);
            var request = JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error });
            if (request.Properties().Any(p=>p.Name is not ("anchor" or "moving" or "maxGap" or "smoothNormals")) ||
                request["anchor"]?.Type!=JTokenType.String || request["moving"]?.Type!=JTokenType.String ||
                (request["smoothNormals"]!=null && request["smoothNormals"].Type!=JTokenType.Boolean) ||
                (request["maxGap"]!=null && request["maxGap"].Type is not (JTokenType.Float or JTokenType.Integer)))
                throw new ArgumentException("Expected anchor, moving, optional maxGap and smoothNormals.");
            string fixedId = (string)request["anchor"], movingId = (string)request["moving"];
            float gap = (float?)request["maxGap"] ?? 0.01f;
            bool smooth = (bool?)request["smoothNormals"] ?? false;
            if (!float.IsFinite(gap) || gap<1e-6f || gap>0.1f)
                throw new ArgumentException("Use a world-space seam tolerance in [0.000001,0.1].");
            var anchor = new Surface(root,fixedId);
            var moving = new Surface(root,movingId);
            var filter = moving.Scan.Filter;
            var mesh = moving.Scan.Mesh;
            var model = filter.GetComponentInParent<UnityShapeModel>();
            if (filter==anchor.Scan.Filter || (model!=null && !model.IsImported && (!model.IsHybrid ||
                !model.EnumerateSemantics().Any(p=>p.Key==filter.transform && p.Value.ShapeType==ShapeTypes.Group))))
                throw new ArgumentException("Move a separate imported or retained original mesh, never a procedural source.");
            if (smooth && (anchor.Normals.Length==0 || moving.Normals.Length==0))
                throw new ArgumentException("Normal matching needs existing normals on both meshes.");

            var boundary = moving.Edges.Where(e=>e.Value==1).Select(e=>e.Key).ToArray();
            var endpoints = boundary.SelectMany(e=>new[]{e.Item1,e.Item2}).GroupBy(i=>i).ToArray();
            if (endpoints.Length==0 || endpoints.Length>20000 || endpoints.Any(g=>g.Count()!=2))
                throw new ArgumentException("Expected simple boundary loops with at most 20000 vertices.");
            var cells = new Dictionary<Vector3Int,List<int>>();
            var origin = moving.Point(endpoints[0].Key);
            Vector3Int Cell(Vector3 p) => Vector3Int.FloorToInt((p-origin)/gap);
            foreach (var i in anchor.Copies.Keys)
            {
                var cell = Cell(anchor.Point(i));
                if (!cells.TryGetValue(cell,out var list)) cells.Add(cell,list=new List<int>());
                list.Add(i);
            }
            var candidates = new Dictionary<int,int>();
            int budget = 4000000;
            foreach (var endpoint in endpoints)
            {
                int i = endpoint.Key;
                var point = moving.Point(i);
                var center = Cell(point);
                for (int x=-1;x<=1;x++)
                for (int y=-1;y<=1;y++)
                for (int z=-1;z<=1;z++)
                {
                    if (!cells.TryGetValue(center+new Vector3Int(x,y,z),out var list)) continue;
                    foreach (int j in list)
                    {
                        if (--budget<0) throw new ArgumentException("Seam matching budget exceeded.");
                        if ((anchor.Point(j)-point).sqrMagnitude>gap*gap) continue;
                        if (!candidates.TryAdd(i,j)) throw new ArgumentException("Ambiguous seam. Reduce maxGap.");
                    }
                }
            }
            var matches = new Dictionary<int,int>();
            int edges = 0;
            foreach (var (a,b) in boundary)
            {
                if (!candidates.TryGetValue(a,out int i) || !candidates.TryGetValue(b,out int j) ||
                    !anchor.Edges.ContainsKey(Key(i,j))) continue;
                matches[a]=i;
                matches[b]=j;
                edges++;
            }
            if (edges==0 || matches.Values.Distinct().Count()!=matches.Count)
                throw new ArgumentException("No unique matching seam edges.");
            var next = (Vector3[])moving.Scan.Points.Clone();
            var normals = (Vector3[])moving.Normals.Clone();
            var toLocal = moving.World.inverse;
            var anchorNormal = anchor.World.inverse.transpose;
            float largest = 0;
            foreach (var pair in matches)
            {
                var world = anchor.Point(pair.Value);
                largest = Mathf.Max(largest,Vector3.Distance(world,moving.Point(pair.Key)));
                foreach (int i in moving.Copies[pair.Key])
                {
                    next[i] = toLocal.MultiplyPoint3x4(world);
                    if (!smooth) continue;
                    // Match the closest compatible split normal instead of averaging across hard edges.
                    var normal = toLocal.transpose.MultiplyVector(moving.Normals[i]).normalized;
                    float best = 0.5f;
                    foreach (int j in anchor.Copies[pair.Value])
                    {
                        if (--budget<0) throw new ArgumentException("Seam normal budget exceeded.");
                        var candidate = anchorNormal.MultiplyVector(anchor.Normals[j]).normalized;
                        float dot = Vector3.Dot(normal,candidate);
                        if (dot<=best) continue;
                        best=dot;
                        normals[i]=moving.World.transpose.MultiplyVector(candidate).normalized;
                    }
                    if (best<=0.5f) throw new ArgumentException("Incompatible normals. Disable smoothNormals to keep a crease.");
                }
            }
            if (next.SequenceEqual(moving.Scan.Points) && normals.SequenceEqual(moving.Normals))
                throw new ArgumentException("Seam already aligned.");
            foreach (var part in moving.Scan.Parts)
            foreach (var f in part.Faces)
            {
                Vector3 Normal(Vector3[] p) => Vector3.Cross(p[f.b]-p[f.a],p[f.c]-p[f.a]);
                float dot = Vector3.Dot(Normal(moving.Scan.Points),Normal(next));
                if (!float.IsFinite(dot) || dot<=0) throw new ArgumentException("Stitch would collapse or invert a face.");
            }
            var changes = new JArray(new JObject { ["anchor"]=fixedId, ["moving"]=movingId,
                ["matchedEdges"]=edges, ["matchedVertices"]=matches.Count, ["maxDisplacement"]=largest,
                ["smoothNormals"]=smooth });
            return JObject.Parse(UnityEditPreview.Stage(root,changes,1,() =>
            {
                UnityModelEdit.RequireScene(root);
                anchor.Verify(root,fixedId,smooth);
                moving.Verify(root,movingId,smooth);
                UnityModelEdit.Commit(() =>
                {
                    var copy = Object.Instantiate(mesh);
                    Undo.RegisterCreatedObjectUndo(copy,"Stitch boundary");
                    copy.name = mesh.name+" Stitched";
                    copy.vertices=next;
                    if (smooth) copy.normals=normals;
                    if (smooth && copy.tangents.Length!=0 && copy.uv.Length!=0) copy.RecalculateTangents();
                    // Ignore orphan vertices retained for per-channel correspondence in hybrid meshes.
                    var bounds = new Bounds(next[moving.Indices[0]],Vector3.zero);
                    foreach (int i in moving.Indices) bounds.Encapsulate(next[i]);
                    copy.bounds=bounds;
                    Undo.RegisterCompleteObjectUndo(filter,"Assign stitched mesh");
                    filter.sharedMesh=copy;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                    foreach (var collider in filter.GetComponents<MeshCollider>().Where(c=>c.sharedMesh==mesh))
                    {
                        Undo.RegisterCompleteObjectUndo(collider,"Update stitched collider");
                        collider.sharedMesh=copy;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
                    }
                });
                return 1;
            }));
        }
    }
}
