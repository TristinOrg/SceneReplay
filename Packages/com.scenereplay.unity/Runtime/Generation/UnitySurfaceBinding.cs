using System;
using UnityEngine;

namespace SceneReplay.Unity
{
    /// <summary>Maps source seam copies to procedural vertices without replacing UV or material layout.</summary>
    [DisallowMultipleComponent]
    public sealed class UnitySurfaceBinding : MonoBehaviour
    {
        [SerializeField] private int[] mapping;
        [SerializeField] private int[] topology;
        [SerializeField] private int count;
        [SerializeField] private string type;
        // Keys are positive-X meridian vertices. Preserve the source angle, local radius ratio
        // and height residual of every seam copy, even when the control mesh is much coarser.
        [SerializeField] private Vector3[] radialSamples;
        [SerializeField] private int radialRows;
        public bool UsesRadialSamples => radialRows>0;

        public void Initialize(Mesh template, int[] indices, string shape)
        {
            radialSamples = null;
            radialRows = 0;
            mapping = indices;
            topology = template.triangles;
            count = template.vertexCount;
            type = shape;
        }

        /// <summary>Bind a verified revolved surface using measured profile rows in template space.</summary>
        public void InitializeRadial(Mesh template,int[] indices,Vector3[] source,int rows)
        {
            if (rows<2 || indices.Length==0 || indices.Length!=source.Length)
                throw new ArgumentException("Expected one radial control per source vertex.");
            var controls=template.vertices;
            var samples=new Vector3[source.Length];
            for (int i=0;i<source.Length;i++)
            {
                int key=indices[i];
                if (key<0 || key>=controls.Length || controls[key].x<=0 || controls[key].z!=0)
                    throw new ArgumentException("Expected a positive meridian radius.");
                var p=source[i];
                var c=controls[key];
                samples[i]=new Vector3(p.x/c.x,p.y-c.y,p.z/c.x);
                if (!float.IsFinite(samples[i].sqrMagnitude))
                    throw new ArgumentException("Invalid source coordinates.");
            }
            Initialize(template,indices,"lowpoly/lathe-profile");
            radialSamples=samples;
            radialRows=rows;
        }

        public void ValidateProfile(int rows,bool open)
        {
            if (UsesRadialSamples && (!open || rows!=radialRows))
                throw new InvalidOperationException("shape.surface.topology: keep the same radial controls.");
        }

        public void Validate(Mesh current, Mesh next, string shape)
        {
            if (mapping == null || mapping.Length == 0 || topology == null || current.vertexCount != mapping.Length ||
                type != shape || count != next.vertexCount || Array.Exists(mapping,i=>i<0 || i>=count) ||
                !System.Linq.Enumerable.SequenceEqual(topology,next.triangles))
                throw new InvalidOperationException("shape.surface.topology: this edit would invalidate the imported UV layout.");
            if (!UsesRadialSamples) return;
            if (radialSamples==null || radialSamples.Length!=mapping.Length)
                throw new InvalidOperationException("shape.surface.mapping: missing radial samples.");
            var original=current.vertices;
            var projected=Project(next);
            var faces=current.triangles;
            for (int i=0;i<faces.Length;i+=3)
            {
                int a=faces[i], b=faces[i+1], c=faces[i+2];
                var old=Vector3.Cross(original[b]-original[a],original[c]-original[a]);
                var changed=Vector3.Cross(projected[b]-projected[a],projected[c]-projected[a]);
                float dot=Vector3.Dot(old,changed);
                if (!float.IsFinite(dot) || dot<=old.sqrMagnitude*1e-6f)
                    throw new InvalidOperationException("shape.surface.fold: edit collapses or reverses a source face.");
            }
        }

        private Vector3[] Project(Mesh next)
        {
            var controls=next.vertices;
            var result=new Vector3[mapping.Length];
            for (int i=0;i<result.Length;i++)
            {
                var c=controls[mapping[i]];
                if (!UsesRadialSamples) result[i]=c;
                else
                {
                    var s=radialSamples[i];
                    result[i]=new Vector3(c.x*s.x,c.y+s.y,c.x*s.z);
                }
            }
            return result;
        }

        /// <summary>Bounds of the retained surface, excluding any unused template samples.</summary>
        public Bounds ProjectedBounds(Mesh next)
        {
            var positions = Project(next);
            var bounds = new Bounds(positions[0],Vector3.zero);
            foreach (var p in positions) bounds.Encapsulate(p);
            return bounds;
        }

        public Mesh Deform(Mesh current,Mesh next)
        {
            var mapped = Project(next);
            var copy = Instantiate(current);
            try
            {
                copy.vertices = mapped;
                copy.RecalculateBounds();
                copy.RecalculateNormals();
                if (copy.tangents.Length > 0 && copy.uv.Length > 0) copy.RecalculateTangents();
                return copy;
            }
            catch
            {
                if (Application.isPlaying) Destroy(copy);
                else DestroyImmediate(copy);
                throw;
            }
        }
    }
}
