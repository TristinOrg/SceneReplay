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
        internal static bool Attach(UnityMeshRegions scan,Part part,Transform t,string type,
            bool probe = false,bool sampledShell = false,bool sampledEnds = false)
        {
            var filter = t.GetComponent<MeshFilter>();
            var template = filter.sharedMesh;
            var local = Matrix4x4.TRS(t.localPosition,t.localRotation,t.localScale);
            if (part.Tube!=null)
            {
                if (type!="lowpoly/profile-sweep" || !part.Tube.Map(template,out var indices)) return false;
                return probe || Transfer(scan,part,t,type,local,template,indices);
            }
            if (part.RadialRows!=null)
            {
                if (type!="lowpoly/lathe-profile" || part.RadialRows.Length!=part.Vertices.Length) return false;
                // Resolve profile anchors geometrically instead of depending on the generator's vertex order.
                var keys=new Dictionary<Vector3,int>();
                var vertices=template.vertices;
                for (int i=0;i<vertices.Length;i++)
                    if (vertices[i].z==0 && vertices[i].x>0) keys.TryAdd(vertices[i],i);
                var indices=new int[part.RadialProfile.Count];
                for (int i=0;i<indices.Length;i++)
                {
                    var point=part.RadialProfile[i];
                    if (!keys.TryGetValue(new Vector3(point.X,point.Y,0),out indices[i])) return false;
                }
                if (part.RadialRows.Any(k=>k<0 || k>=indices.Length) ||
                    part.RadialRows.Distinct().Count()!=indices.Length) return false;
                return probe || Transfer(scan,part,t,type,local,template,part.RadialRows.Select(k=>indices[k]).ToArray());
            }
            var controls=template.vertices;
            var projected = controls.Select(local.MultiplyPoint3x4).ToArray();
            float eps = part.Box.size.magnitude*0.00005f;
            if (eps<=0 || !float.IsFinite(eps)) return false;
            var cells=new Dictionary<Vector3Int,List<int>>();
            Vector3Int Cell(Vector3 v)=>Vector3Int.FloorToInt((v-part.Box.center)/eps);
            for (int i=0;i<projected.Length;i++)
            {
                var key=Cell(projected[i]);
                if (!cells.TryGetValue(key,out var list)) cells.Add(key,list=new List<int>());
                list.Add(i);
            }
            int budget=4000000;
            var matched=new bool[projected.Length];
            var mapping = new int[part.Vertices.Length];
            Vector2Int[] corners=null;
            Vector3[] weights=null;
            int[] faces=null;
            int[] stripKeys=null;
            // Always refer to the strip copy of a control. Ear clipping may change
            // the order of generated cap triangles after a section edit.
            if (sampledEnds)
            {
                corners=new Vector2Int[mapping.Length];
                weights=new Vector3[mapping.Length];
                faces=template.triangles;
                stripKeys=new int[controls.Length];
                var index=new Dictionary<Vector3,int>();
                for (int i=0;i<controls.Length;i++) index[controls[i]]=i;
                for (int i=0;i<controls.Length;i++) stripKeys[i]=index[controls[i]];
            }
            var inverse=local.inverse;
            for (int j=0;j<mapping.Length;j++)
            {
                Vector3 p=scan.Points[part.Vertices[j]];
                var center=Cell(p);
                float best=float.PositiveInfinity;
                for (int x=-1;x<=1;x++)
                for (int y=-1;y<=1;y++)
                for (int z=-1;z<=1;z++)
                {
                    if (!cells.TryGetValue(center+new Vector3Int(x,y,z),out var list)) continue;
                    foreach (int i in list)
                    {
                        if (--budget<0) return false;
                        float distance=(projected[i]-p).sqrMagnitude;
                        if (distance>eps*eps) continue;
                        matched[i]=true;
                        if (distance<best) { best=distance; mapping[j]=i; }
                    }
                }
                if (float.IsFinite(best))
                {
                    if (sampledEnds)
                    {
                        mapping[j]=stripKeys[mapping[j]];
                        weights[j]=Vector3.right;
                    }
                    continue;
                }
                if (!sampledEnds) return false;
                // Only a planar end triangle may host an interior source vertex.
                // Require a convex combination that reproduces its source position.
                var q=inverse.MultiplyPoint3x4(p);
                bool found=false;
                for (int k=0;k<faces.Length;k+=3)
                {
                    if (--budget<0) return false;
                    int a=stripKeys[faces[k]],b=stripKeys[faces[k+1]],c=stripKeys[faces[k+2]];
                    var origin=controls[a];
                    if (controls[b].z!=origin.z || controls[c].z!=origin.z) continue;
                    var ab=controls[b]-origin;
                    var ac=controls[c]-origin;
                    var ap=q-origin;
                    float det=ab.x*ac.y-ab.y*ac.x;
                    if (Mathf.Abs(det)<1e-12f) continue;
                    float u=(ap.x*ac.y-ap.y*ac.x)/det;
                    float v=(ab.x*ap.y-ab.y*ap.x)/det;
                    if (!float.IsFinite(u+v) || u< -1e-5f || v< -1e-5f || u+v>1.00001f) continue;
                    var w=Vector3.Max(Vector3.zero,new Vector3(1-u-v,u,v));
                    w/=w.x+w.y+w.z;
                    var hit=projected[a]*w.x+projected[b]*w.y+projected[c]*w.z;
                    if ((p-hit).sqrMagnitude>eps*eps) continue;
                    mapping[j]=a;
                    corners[j]=new Vector2Int(b,c);
                    weights[j]=w;
                    found=true;
                    break;
                }
                if (!found) return false;
            }
            // Only verified mixed-resolution shells may omit template sectors in a sparse ring.
            if (!sampledShell && matched.Any(m=>!m)) return false;
            return probe || Transfer(scan,part,t,type,local,template,mapping,corners,weights);
        }

        private static bool Transfer(UnityMeshRegions scan,Part part,Transform t,string type,
            Matrix4x4 local,Mesh template,int[] mapping,Vector2Int[] corners=null,Vector3[] weights=null)
        {
            var filter=t.GetComponent<MeshFilter>();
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
            var binding=Undo.AddComponent<UnitySurfaceBinding>(t.gameObject);
            if (part.Tube!=null) part.Tube.Attach(binding,template,mapping);
            else if (part.RadialRows!=null) binding.InitializeRadial(template,mapping,mesh.vertices,part.RadialProfile.Count);
            else if (corners!=null) binding.InitializeCage(template,mapping,corners,weights);
            else binding.Initialize(template,mapping,type);
            if (type=="lowpoly/profile-cage") binding.PreserveCageDetail(template,mesh.vertices);
            return true;
        }
    }
}
