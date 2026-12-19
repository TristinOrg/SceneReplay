using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Deterministic scanline Boolean operations for closed static components.</summary>
    public static class UnitySolidBoolean
    {
        private static bool[,,] Sample(UnityMeshRegions scan, Part part, Vector3 origin, float cell, int n)
        {
            var rays = new List<float>[n,n];
            var edges = new HashSet<(Vector3,Vector3)>();
            int budget = 12000000;
            void Edge(Vector3 u,Vector3 v)
            {
                if (!edges.Add((u,v))) throw new ArgumentException("Non-manifold operand.");
            }
            foreach (var f in part.Faces)
            {
                var a = scan.Points[f.a]; var b = scan.Points[f.b]; var c = scan.Points[f.c];
                Edge(a,b); Edge(b,c); Edge(c,a);
                a = (a-origin)/cell; b = (b-origin)/cell; c = (c-origin)/cell;
                var u = b-a; var v = c-a;
                float det = u.x*v.y-u.y*v.x;
                if (Mathf.Abs(det) < 1e-9f) continue;
                var min = Vector3Int.FloorToInt(Vector3.Min(a,Vector3.Min(b,c)));
                var max = Vector3Int.FloorToInt(Vector3.Max(a,Vector3.Max(b,c)));
                for (int x = Mathf.Max(0,min.x); x <= Mathf.Min(n-1,max.x); x++)
                for (int y = Mathf.Max(0,min.y); y <= Mathf.Min(n-1,max.y); y++)
                {
                    if (--budget < 0) throw new ArgumentException("Reduce resolution or simplify operands.");
                    // Subpixel offsets avoid exact edge hits on regularly triangulated caps.
                    float dx = x+0.50013f-a.x, dy = y+0.50031f-a.y;
                    float s = (dx*v.y-dy*v.x)/det, t = (dy*u.x-dx*u.y)/det;
                    if (s < 0 || t < 0 || s+t > 1) continue;
                    (rays[x,y] ??= new List<float>()).Add(a.z+s*u.z+t*v.z);
                }
            }
            if (edges.Any(e => !edges.Contains((e.Item2,e.Item1)))) throw new ArgumentException("Use closed oriented operands.");
            var result = new bool[n,n,n];
            for (int x = 0; x < n; x++)
            for (int y = 0; y < n; y++)
            {
                var hits = rays[x,y];
                if (hits == null) continue;
                hits.Sort();
                if (hits.Count%2 != 0) throw new ArgumentException("Ambiguous boundary. Try another resolution.");
                int next = 0;
                for (int z = 0; z < n; z++)
                {
                    while (next < hits.Count && hits[next] < z+0.5f) next++;
                    result[x,y,z] = next%2 == 1;
                }
            }
            return result;
        }

        /// <summary>Create a separate undoable solid in mesh-local coordinates.</summary>
        public static JObject Run(GameObject root, string json)
        {
            var request = JObject.Parse(json);
            string op = (string)request["operation"];
            int n = (int?)request["resolution"] ?? 48;
            if (op is not ("union" or "difference" or "intersection") || n < 8 || n > 96)
                throw new ArgumentException("Use union, difference or intersection at resolution 8–96.");
            var scan = new UnityMeshRegions(root,(string)request["focus"]);
            Part Operand(string key) => scan.Parts.SingleOrDefault(p => p.Id == (string)request[key]) ??
                throw new ArgumentException("Unknown operand " + key);
            var left = Operand("a"); var right = Operand("b");
            if (left == right) throw new ArgumentException("Choose distinct regions.");
            if ((string)request["mode"] == "precision") return UnityConvexBoolean.Run(scan,left,right,op);
            if (request["mode"] != null && (string)request["mode"] != "voxel")
                throw new ArgumentException("Expected voxel or precision mode.");
            var bounds = left.Box;
            bounds.Encapsulate(right.Box);
            var origin = bounds.min;
            float step = Mathf.Max(bounds.size.x,bounds.size.y,bounds.size.z)/n;
            var a = Sample(scan,left,origin,step,n);
            var b = Sample(scan,right,origin,step,n);
            int cells = 0;
            for (int x = 0; x < n; x++)
            for (int y = 0; y < n; y++)
            for (int z = 0; z < n; z++)
            {
                bool l = a[x,y,z], r = b[x,y,z];
                a[x,y,z] = op == "union" ? l || r : op == "difference" ? l && !r : l && r;
                if (a[x,y,z]) cells++;
            }
            if (cells == 0) throw new ArgumentException("Empty Boolean result at this resolution.");
            var points = new List<Vector3>();
            var indices = new List<int>();
            var axes = new[] { Vector3Int.right,Vector3Int.up,Vector3Int.forward };
            for (int x = 0; x < n; x++)
            for (int y = 0; y < n; y++)
            for (int z = 0; z < n; z++)
            {
                if (!a[x,y,z]) continue;
                var p = new Vector3Int(x,y,z);
                for (int k = 0; k < 3; k++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    var q = p + axes[k]*sign;
                    if (q[k] >= 0 && q[k] < n && a[q.x,q.y,q.z]) continue;
                    if (indices.Count >= 600000) throw new ArgumentException("Reduce resolution for fewer faces.");
                    var v = sign > 0 ? q : p;
                    var u = axes[(k+(sign>0 ? 1 : 2))%3];
                    var w = axes[(k+(sign>0 ? 2 : 1))%3];
                    int i = points.Count;
                    foreach (var corner in new[] { v,v+u,v+u+w,v+w }) points.Add(origin+(Vector3)corner*step);
                    indices.AddRange(new[] { i,i+1,i+2,i,i+2,i+3 });
                }
            }
            Create(scan,op,points,indices);
            return new JObject { ["cellSize"] = step, ["occupied"] = cells, ["volume"] = cells*step*step*step,
                ["triangles"] = indices.Count/3 };
        }

        internal static void Create(UnityMeshRegions scan,string op,List<Vector3> points,List<int> indices)
        {
            UnityModelEdit.Commit(() =>
            {
                var result = new GameObject("Solid " + op);
                Undo.RegisterCreatedObjectUndo(result,"Solid result");
                var mesh = new Mesh { name = op, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                mesh.SetVertices(points);
                mesh.SetTriangles(indices,0);
                mesh.RecalculateNormals();
                Undo.RegisterCreatedObjectUndo(mesh,"Solid mesh");
                Undo.AddComponent<MeshFilter>(result).sharedMesh = mesh;
                Undo.AddComponent<MeshRenderer>(result).sharedMaterial = scan.Filter.GetComponent<MeshRenderer>()?.sharedMaterial;
                Undo.AddComponent<UnityShapeModel>(result).BindNative(new Dictionary<Transform,string> { [result.transform] = "solid" });
                Selection.activeGameObject = result;
            });
        }
    }
}
