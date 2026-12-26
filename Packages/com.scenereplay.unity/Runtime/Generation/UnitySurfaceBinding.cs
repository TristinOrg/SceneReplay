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
        public bool UsesSweepSamples => sweepWidth>0;
        [SerializeField] private Vector2Int[] capCorners;
        [SerializeField] private Vector3[] capWeights;
        [SerializeField] private Vector3[] cageOffsets;
        public bool UsesCapSamples => capCorners?.Length>0 || capWeights?.Length>0;
        [SerializeField] private int sweepWidth;
        [SerializeField] private int[] sweepKeys;
        [SerializeField] private Vector3[] sweepWeights;

        public void Initialize(Mesh template, int[] indices, string shape)
        {
            cageOffsets=null;
            capCorners=null;
            capWeights=null;
            sweepWidth=0;
            sweepKeys=null;
            sweepWeights=null;
            radialSamples = null;
            radialRows = 0;
            mapping = indices;
            topology = template.triangles;
            count = template.vertexCount;
            type = shape;
        }

        /// <summary>Bind interior points on planar end caps to their cage triangles.</summary>
        public void InitializeCage(Mesh template,int[] indices,Vector2Int[] corners,Vector3[] weights)
        {
            if (indices.Length==0 || indices.Length!=corners.Length || indices.Length!=weights.Length ||
                Array.Exists(indices,i=>i<0 || i>=template.vertexCount) ||
                Array.Exists(corners,c=>c.x<0 || c.y<0 || c.x>=template.vertexCount || c.y>=template.vertexCount) ||
                Array.Exists(weights,w=>!float.IsFinite(w.sqrMagnitude) || w.x<0 || w.y<0 || w.z<0 ||
                    Mathf.Abs(w.x+w.y+w.z-1)>1e-5f))
                throw new ArgumentException("Expected valid cage controls and barycentric samples.");
            Initialize(template,indices,"lowpoly/profile-cage");
            capCorners=corners;
            capWeights=weights;
        }

        /// <summary>Retain the measured sub-control detail of imported profile cages.
        /// Always apply it relative to the original cage, never to the last edited mesh.</summary>
        public void PreserveCageDetail(Mesh template,Vector3[] source)
        {
            if (type!="lowpoly/profile-cage" || source==null || source.Length!=mapping.Length ||
                template.vertexCount!=count || cageOffsets?.Length>0)
                throw new ArgumentException("Expected the original cage and one position per sample.");
            var positions=Project(template);
            float limit=template.bounds.size.sqrMagnitude*1e-7f;
            for (int i=0;i<positions.Length;i++)
            {
                var residual=source[i]-positions[i];
                if (!float.IsFinite(residual.sqrMagnitude) || residual.sqrMagnitude>limit)
                    throw new ArgumentException("Cage correspondence exceeds source tolerance.");
                positions[i]=residual;
            }
            cageOffsets=positions;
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

        /// <summary>Bind triangle fans in transported sweep frames, including nonuniform source end sections.</summary>
        public void InitializeSweep(Mesh template,int[] indices,int width,int[] keys,Vector3[] weights)
        {
            if (width<3 || keys.Length<2*width || keys.Length%width!=0 ||
                indices.Length==0 || weights.Length!=indices.Length ||
                Array.Exists(indices,k=>k<0 || k>=keys.Length) ||
                Array.Exists(keys,k=>k<0 || k>=template.vertexCount))
                throw new ArgumentException("Expected a complete sweep correspondence.");
            Initialize(template,indices,"lowpoly/profile-sweep");
            sweepWidth=width;
            sweepKeys=keys;
            sweepWeights=weights;
        }

        public void ValidateSweep(int width,int stations)
        {
            if (sweepWidth>0 && (width!=sweepWidth || sweepKeys==null || stations*sweepWidth!=sweepKeys.Length))
                throw new InvalidOperationException("shape.surface.topology: retain the original sweep controls.");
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
            if (!UsesRadialSamples && sweepWidth==0 && !UsesCapSamples && !(cageOffsets?.Length>0)) return;
            if (UsesRadialSamples && (radialSamples==null || radialSamples.Length!=mapping.Length))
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

        private Vector3[] ProjectSweep(Vector3[] controls)
        {
            int n=sweepWidth;
            if (sweepKeys==null || sweepKeys.Length%n!=0 || sweepWeights==null || sweepWeights.Length!=mapping.Length ||
                Array.Exists(mapping,i=>i>=sweepKeys.Length) || Array.Exists(sweepKeys,k=>k<0 || k>=controls.Length))
                throw new InvalidOperationException("shape.surface.mapping: corrupt sweep samples.");
            var centers=new Vector3[sweepKeys.Length/n];
            var normals=new Vector3[centers.Length];
            for (int j=0;j<centers.Length;j++)
            {
                Vector3 Point(int k)=>controls[sweepKeys[j*n+k%n]];
                for (int k=0;k<n;k++) centers[j]+=Point(k)/n;
                for (int k=0;k<n;k++)
                    normals[j]+=Vector3.Cross(Point(k)-centers[j],Point(k+1)-centers[j]);
                float length=normals[j].magnitude;
                if (length<=0 || !float.IsFinite(length))
                    throw new InvalidOperationException("shape.surface.fold: invalid sweep section.");
                normals[j]/=length;
            }
            var result=new Vector3[mapping.Length];
            for (int i=0;i<result.Length;i++)
            {
                int k=mapping[i], j=k/n;
                var center=centers[j];
                var w=sweepWeights[i];
                result[i]=center+w.x*(controls[sweepKeys[k]]-center)+
                    w.y*(controls[sweepKeys[j*n+(k+1)%n]]-center)+w.z*normals[j];
            }
            return result;
        }

        private Vector3[] Project(Mesh next)
        {
            var controls=next.vertices;
            if (sweepWidth>0) return ProjectSweep(controls);
            if (UsesCapSamples && (capCorners==null || capWeights==null || capCorners.Length!=mapping.Length ||
                capWeights.Length!=mapping.Length || Array.Exists(capCorners,c=>c.x<0 || c.y<0 ||
                    c.x>=controls.Length || c.y>=controls.Length)))
                throw new InvalidOperationException("shape.surface.mapping: invalid cage samples.");
            bool detail=cageOffsets?.Length>0;
            if (detail && (type!="lowpoly/profile-cage" || cageOffsets.Length!=mapping.Length))
                throw new InvalidOperationException("shape.surface.mapping: invalid cage detail.");
            var result=new Vector3[mapping.Length];
            for (int i=0;i<result.Length;i++)
            {
                var c=controls[mapping[i]];
                if (UsesCapSamples)
                {
                    var w=capWeights[i];
                    var keys=capCorners[i];
                    result[i]=c*w.x+controls[keys.x]*w.y+controls[keys.y]*w.z;
                }
                else if (!UsesRadialSamples) result[i]=c;
                else
                {
                    var s=radialSamples[i];
                    result[i]=new Vector3(c.x*s.x,c.y+s.y,c.x*s.z);
                }
                if (detail) result[i]+=cageOffsets[i];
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
