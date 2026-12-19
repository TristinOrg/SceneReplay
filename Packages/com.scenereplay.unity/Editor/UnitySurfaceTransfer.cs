using System;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Part = SceneReplay.Unity.Editor.UnityMeshRegions.Region;

namespace SceneReplay.Unity.Editor
{
    internal static class UnitySurfaceTransfer
    {
        // Match in source coordinates. A topological mismatch must not silently lose texture seams.
        internal static bool Attach(UnityMeshRegions scan,Part part,Transform t,string type,bool probe = false)
        {
            var filter = t.GetComponent<MeshFilter>();
            var template = filter.sharedMesh;
            var local = Matrix4x4.TRS(t.localPosition,t.localRotation,t.localScale);
            var projected = template.vertices.Select(local.MultiplyPoint3x4).ToArray();
            if ((long)projected.Length*part.Vertices.Length > 4000000) return false;
            float eps = part.Box.size.magnitude*0.00005f;
            var mapping = new int[part.Vertices.Length];
            for (int j = 0; j < mapping.Length; j++)
            {
                var p = scan.Points[part.Vertices[j]];
                int k = Array.FindIndex(projected,v => (p-v).sqrMagnitude <= eps*eps);
                if (k < 0) return false;
                mapping[j] = k;
            }
            if (projected.Any(p => !part.Vertices.Any(i => (scan.Points[i]-p).sqrMagnitude <= eps*eps))) return false;
            if (probe) return true;
            var remap = part.Vertices.Select((v,i) => (v,i)).ToDictionary(x => x.v,x => x.i);
            var mesh = new Mesh { name = part.Id + " UV", indexFormat = scan.Mesh.indexFormat };
            Undo.RegisterCreatedObjectUndo(mesh,"Transfer surface");
            var inv = local.inverse;
            mesh.vertices = part.Vertices.Select(i => inv.MultiplyPoint3x4(scan.Points[i])).ToArray();
            var colors = scan.Mesh.colors;
            if (colors.Length>0) mesh.colors = part.Vertices.Select(i=>colors[i]).ToArray();
            var normals = scan.Mesh.normals;
            if (normals.Length > 0) mesh.normals = part.Vertices.Select(i => local.transpose.MultiplyVector(normals[i]).normalized).ToArray();
            var tangents = scan.Mesh.tangents;
            if (tangents.Length > 0) mesh.tangents = part.Vertices.Select(i =>
            {
                var d = inv.MultiplyVector(tangents[i]).normalized;
                return new Vector4(d.x,d.y,d.z,tangents[i].w);
            }).ToArray();
            for (int k = 0; k < 8; k++)
            {
                var uv = new List<Vector4>();
                scan.Mesh.GetUVs(k,uv);
                if (uv.Count > 0) mesh.SetUVs(k,part.Vertices.Select(i => uv[i]).ToList());
            }
            mesh.subMeshCount = scan.Mesh.subMeshCount;
            foreach (var slot in part.Faces.GroupBy(f => f.slot))
                mesh.SetTriangles(slot.SelectMany(f => new[] { remap[f.a],remap[f.b],remap[f.c] }).ToArray(),slot.Key);
            if (normals.Length == 0) mesh.RecalculateNormals();
            filter.sharedMesh = mesh;
            var renderer = t.GetComponent<MeshRenderer>();
            renderer.SetPropertyBlock(null);
            renderer.sharedMaterials = scan.Filter.GetComponent<MeshRenderer>().sharedMaterials;
            Undo.AddComponent<UnitySurfaceBinding>(t.gameObject).Initialize(template,mapping,type);
            return true;
        }
    }
}
