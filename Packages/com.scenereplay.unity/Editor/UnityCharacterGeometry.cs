using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Compare deformed, world-space vertices, not the rest mesh or renderer bounds.</summary>
    internal sealed class UnityCharacterGeometry
    {
        private readonly Dictionary<Renderer,(Mesh mesh,Vector3[] positions)> original=new();
        private readonly GameObject root;
        private int remaining=1000000;

        internal UnityCharacterGeometry(GameObject root)
        {
            this.root=root;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var mesh=Source(renderer);
                if (mesh==null) continue;
                remaining-=mesh.vertexCount;
                if (remaining<0 || original.Count>=256)
                    throw new ArgumentException("shape.character.limit: select at most 1M vertices across 256 renderers.");
                original.Add(renderer,(mesh,Positions(renderer,mesh)));
            }
        }

        private static Mesh Source(Renderer r)=>r is SkinnedMeshRenderer skin ? skin.sharedMesh :
            r is MeshRenderer ? r.GetComponent<MeshFilter>()?.sharedMesh : null;

        internal static Vector3[] Positions(Renderer renderer,Mesh source)
        {
            Mesh temporary=null;
            try
            {
                if (renderer is SkinnedMeshRenderer skin)
                {
                    temporary=new Mesh();
                    // Transforming to world space below must apply the FBX unit scale exactly once.
                    skin.BakeMesh(temporary,true);
                    source=temporary;
                }
                var points=source.vertices;
                var transform=renderer.localToWorldMatrix;
                for (int i=0;i<points.Length;i++)
                {
                    points[i]=transform.MultiplyPoint3x4(points[i]);
                    if (!float.IsFinite(points[i].sqrMagnitude))
                        throw new InvalidOperationException("shape.character.invalid: non-finite deformed vertex.");
                }
                return points;
            }
            finally { if (temporary!=null) Object.DestroyImmediate(temporary); }
        }

        internal JObject Verify(float? maximum)
        {
            float peak=0;
            int moved=0,vertices=0;
            foreach (var item in original)
            {
                var renderer=item.Key;
                var (mesh,before)=item.Value;
                if (renderer==null || !renderer.transform.IsChildOf(root.transform) || mesh==null || mesh!=Source(renderer))
                    throw new InvalidOperationException("shape.character.changed: missing or replaced source surface.");
                var after=Positions(renderer,mesh);
                if (after.Length!=before.Length)
                    throw new InvalidOperationException("shape.character.changed: vertex count changed.");
                for (int i=0;i<after.Length;i++)
                {
                    float d=Vector3.Distance(before[i],after[i]);
                    if (!float.IsFinite(d)) throw new InvalidOperationException("shape.character.invalid: excessive displacement.");
                    peak=Mathf.Max(d,peak);
                    if (d>1e-7f) moved++;
                }
                vertices+=after.Length;
                for (int slot=0;slot<mesh.subMeshCount;slot++)
                {
                    if (mesh.GetTopology(slot)!=MeshTopology.Triangles) continue;
                    var indices=mesh.GetTriangles(slot);
                    for (int i=0;i<indices.Length;i+=3)
                    {
                        int a=indices[i],b=indices[i+1],c=indices[i+2];
                        float Area2(Vector3[] v)=>Vector3.Cross(v[b]-v[a],v[c]-v[a]).sqrMagnitude;
                        float old=Area2(before),next=Area2(after);
                        if (!float.IsFinite(next) || old>1e-22f && next<old*1e-12f)
                            throw new InvalidOperationException("shape.character.collapse: a deformed triangle collapsed.");
                    }
                }
            }
            if (vertices>0 && moved==0)
                throw new InvalidOperationException("shape.character.noChange: no rendered vertex moved.");
            if (maximum.HasValue && (vertices==0 || peak>maximum.Value))
                throw new InvalidOperationException("shape.character.displacement: vertex movement exceeds the requested limit or cannot be measured.");
            return new JObject { ["vertices"]=vertices,["movedVertices"]=moved,["maxDisplacement"]=peak,
                ["renderers"]=original.Count,["geometryVerified"]=vertices>0 };
        }
    }
}
