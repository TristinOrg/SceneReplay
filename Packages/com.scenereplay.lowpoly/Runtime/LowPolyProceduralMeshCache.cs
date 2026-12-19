using static SceneReplay.LowPoly.LowPolyMeshFactory;
using SceneReplay.Unity;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SceneReplay.LowPoly
{
    /// <summary>
    /// Creates and shares immutable procedural meshes for equivalent Low Poly parameters.
    /// </summary>
    internal static class LowPolyProceduralMeshCache
    {
        private static readonly Dictionary<MeshKey, Mesh>                    Meshes        = new();
        private static readonly Dictionary<int, List<ProfileMeshEntry>>      ProfileMeshes = new();
        private static readonly Dictionary<int, List<LoftMeshEntry>>         LoftMeshes    = new();
        private static readonly Dictionary<int, List<LatheMeshEntry>>        LatheMeshes   = new();
        private static readonly Dictionary<int, List<CageMeshEntry>>         CageMeshes    = new();

        public static Mesh GetWedge()
        {
            MeshKey key = new(LowPolyShapeTypes.Wedge, 0f, 0f, 0f, 0f);
            return GetOrCreate(key, CreateWedge);
        }

        public static Mesh GetFrustum(float topWidth, float topDepth, float bottomWidth, float bottomDepth)
        {
            MeshKey key = new(
                LowPolyShapeTypes.Frustum,
                topWidth,
                topDepth,
                bottomWidth,
                bottomDepth);
            return GetOrCreate(key, () => CreateFrustum(topWidth, topDepth, bottomWidth, bottomDepth));
        }

        public static Mesh GetExtrudedProfile(
            IList<ForgeVector2> profile,
            float                depth,
            float                bevel,
            int                  bevelSegments,
            int                  smoothing)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));

            if (profile.Count < 3)
                throw new ArgumentException("Extruded profiles require at least three points.", nameof(profile));

            if (depth <= 0f)
                throw new ArgumentOutOfRangeException(nameof(depth), depth, "Profile depth must be positive.");

            if (bevel < 0f || bevel * 2f >= depth)
                throw new ArgumentOutOfRangeException(
                    nameof(bevel),
                    bevel,
                    "Profile bevel must be non-negative and less than half the profile depth.");

            if (bevelSegments < 1 || bevelSegments > 8)
                throw new ArgumentOutOfRangeException(nameof(bevelSegments));

            ValidateSmoothing(smoothing);

            int hash = GetProfileHash(profile, depth, bevel, bevelSegments, smoothing);
            if (ProfileMeshes.TryGetValue(hash, out List<ProfileMeshEntry> entries))
            {
                for (int index = entries.Count - 1; index >= 0; index--)
                {
                    ProfileMeshEntry entry = entries[index];
                    if (entry.Mesh == null)
                    {
                        entries.RemoveAt(index);
                        continue;
                    }

                    if (entry.Matches(profile, depth, bevel, bevelSegments, smoothing))
                        return entry.Mesh;
                }
            }
            else
            {
                entries = new();
                ProfileMeshes.Add(hash, entries);
            }

            ForgeVector2[] points = CopyProfile(profile);
            Mesh           mesh   = CreateExtrudedProfile(
                SmoothProfile(points, smoothing, true),
                depth,
                bevel,
                bevelSegments);
            entries.Add(new(points, depth, bevel, bevelSegments, smoothing, mesh));
            UnityResourceCache.Retain(mesh, () =>
            {
                entries.RemoveAll(entry => ReferenceEquals(entry.Mesh, mesh));
                if (entries.Count == 0 && ProfileMeshes.TryGetValue(hash, out var bucket) && ReferenceEquals(bucket, entries))
                    ProfileMeshes.Remove(hash);
            });
            return mesh;
        }

        public static Mesh GetProfileLoft(
            IList<ForgeVector2>       profile,
            IList<ShapeProfileSection> sections,
            int                        subdivisions,
            bool                       smoothNormals,
            int                        smoothing)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));

            if (profile.Count < 3)
                throw new ArgumentException("Profile lofts require at least three points.", nameof(profile));

            ValidateLoftSections(sections);
            if (subdivisions < 0 || subdivisions > 8)
                throw new ArgumentOutOfRangeException(nameof(subdivisions));

            ValidateSmoothing(smoothing);

            int hash = GetLoftHash(profile, sections, subdivisions, smoothNormals, smoothing);
            if (LoftMeshes.TryGetValue(hash, out List<LoftMeshEntry> entries))
            {
                for (int index = entries.Count - 1; index >= 0; index--)
                {
                    LoftMeshEntry entry = entries[index];
                    if (entry.Mesh == null)
                    {
                        entries.RemoveAt(index);
                        continue;
                    }

                    if (entry.Matches(profile, sections, subdivisions, smoothNormals, smoothing))
                        return entry.Mesh;
                }
            }
            else
            {
                entries = new();
                LoftMeshes.Add(hash, entries);
            }

            ForgeVector2[] points   = CopyProfile(profile);
            LoftSection[] loft      = CopySections(sections);
            Mesh          mesh      = CreateProfileLoft(
                SmoothProfile(points, smoothing, true),
                loft,
                subdivisions,
                smoothNormals);
            entries.Add(new(points, loft, subdivisions, smoothNormals, smoothing, mesh));
            UnityResourceCache.Retain(mesh, () =>
            {
                entries.RemoveAll(entry => ReferenceEquals(entry.Mesh, mesh));
                if (entries.Count == 0 && LoftMeshes.TryGetValue(hash, out var bucket) && ReferenceEquals(bucket, entries))
                    LoftMeshes.Remove(hash);
            });
            return mesh;
        }

        public static Mesh GetLatheProfile(
            IList<ForgeVector2> profile,
            int                  radialSegments,
            bool                 smoothNormals,
            int                  smoothing,
            bool                 openShell)
        {
            ValidateSmoothing(smoothing);
            ValidateLatheProfile(profile, radialSegments, openShell, smoothing);
            int hash = GetLatheHash(profile, radialSegments, smoothNormals, smoothing, openShell);
            if (LatheMeshes.TryGetValue(hash, out List<LatheMeshEntry> entries))
            {
                for (int index = entries.Count - 1; index >= 0; index--)
                {
                    LatheMeshEntry entry = entries[index];
                    if (entry.Mesh == null)
                    {
                        entries.RemoveAt(index);
                        continue;
                    }

                    if (entry.Matches(profile, radialSegments, smoothNormals, smoothing, openShell))
                        return entry.Mesh;
                }
            }
            else
            {
                entries = new();
                LatheMeshes.Add(hash, entries);
            }

            ForgeVector2[] points = CopyProfile(profile);
            ForgeVector2[] prepared = SmoothProfile(points, smoothing, false);
            if (openShell && smoothing > 0)
                ValidateOpenShell(prepared);
            Mesh mesh = CreateLatheProfile(prepared, radialSegments, smoothNormals, openShell);
            entries.Add(new(points, radialSegments, smoothNormals, smoothing, openShell, mesh));
            UnityResourceCache.Retain(mesh, () =>
            {
                entries.RemoveAll(entry => ReferenceEquals(entry.Mesh, mesh));
                if (entries.Count == 0 && LatheMeshes.TryGetValue(hash, out var bucket) && ReferenceEquals(bucket, entries))
                    LatheMeshes.Remove(hash);
            });
            return mesh;
        }

        public static Mesh GetProfileCage(
            IList<ShapeProfileCageSection> sections,
            int                             subdivisions,
            bool                            smoothNormals,
            int                             smoothing)
        {
            ValidateCageSections(sections);
            if (subdivisions < 0 || subdivisions > 8)
                throw new ArgumentOutOfRangeException(nameof(subdivisions));

            ValidateSmoothing(smoothing);

            int hash = GetCageHash(sections, subdivisions, smoothNormals, smoothing);
            if (CageMeshes.TryGetValue(hash, out List<CageMeshEntry> entries))
            {
                for (int index = entries.Count - 1; index >= 0; index--)
                {
                    CageMeshEntry entry = entries[index];
                    if (entry.Mesh == null)
                    {
                        entries.RemoveAt(index);
                        continue;
                    }

                    if (entry.Matches(sections, subdivisions, smoothNormals, smoothing))
                        return entry.Mesh;
                }
            }
            else
            {
                entries = new();
                CageMeshes.Add(hash, entries);
            }

            CageSection[] snapshot = CopyCageSections(sections);
            Mesh          mesh     = CreateProfileCage(snapshot, subdivisions, smoothNormals, smoothing);
            entries.Add(new(snapshot, subdivisions, smoothNormals, smoothing, mesh));
            UnityResourceCache.Retain(mesh, () =>
            {
                entries.RemoveAll(entry => ReferenceEquals(entry.Mesh, mesh));
                if (entries.Count == 0 && CageMeshes.TryGetValue(hash, out var bucket) && ReferenceEquals(bucket, entries))
                    CageMeshes.Remove(hash);
            });
            return mesh;
        }

        private static void ValidateCageSections(IList<ShapeProfileCageSection> sections)
        {
            if (sections == null)
                throw new ArgumentNullException(nameof(sections));

            if (sections.Count < 2)
                throw new ArgumentException("Profile cages require at least two sections.", nameof(sections));

            int pointCount = -1;
            for (int index = 0; index < sections.Count; index++)
            {
                ShapeProfileCageSection section = sections[index] ??
                                                  throw new ArgumentException(
                                                      "Profile cage sections cannot contain null entries.",
                                                      nameof(sections));
                if (section.Profile == null || section.Profile.Count < 3)
                    throw new ArgumentException(
                        "Profile cage sections require at least three points.", nameof(sections));

                if (index > 0 && section.Z <= sections[index - 1].Z)
                    throw new ArgumentException(
                        "Profile cage sections must be ordered by increasing depth.", nameof(sections));

                if (pointCount >= 0 && section.Profile.Count != pointCount)
                    throw new ArgumentException(
                        "Profile cage sections must use the same point count.", nameof(sections));

                pointCount = section.Profile.Count;
            }
        }

        private static void ValidateLatheProfile(IList<ForgeVector2> profile, int radialSegments, bool openShell, int smoothing)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));

            if (profile.Count < 2)
                throw new ArgumentException("Lathe profiles require at least two radius-height points.", nameof(profile));

            if (radialSegments < 3 || radialSegments > 64)
                throw new ArgumentOutOfRangeException(nameof(radialSegments));

            if (openShell)
            {
                if ((((long)profile.Count << smoothing) - 1) * radialSegments * 4 > 60000)
                    throw new ArgumentException("Open lathe exceeds 60,000 vertices.", nameof(profile));
                ValidateOpenShell(profile);
                return;
            }
            float previousHeight = float.NegativeInfinity;
            foreach (ForgeVector2 point in profile)
            {
                if (point.X < 0f)
                    throw new ArgumentOutOfRangeException(nameof(profile), "Lathe profile radii cannot be negative.");

                if (point.Y <= previousHeight)
                    throw new ArgumentException("Lathe profile heights must be strictly increasing.", nameof(profile));

                previousHeight = point.Y;
            }
        }

        // A positive-radius surface of revolution is simple if its open meridian is simple.
        private static void ValidateOpenShell(IList<ForgeVector2> profile)
        {
            static double Turn(ForgeVector2 a, ForgeVector2 b, ForgeVector2 c) =>
                ((double)b.X-a.X)*(c.Y-(double)a.Y) - ((double)b.Y-a.Y)*(c.X-(double)a.X);

            static bool Separate(float a, float b, float c, float d) =>
                Math.Max(a,b) < Math.Min(c,d) || Math.Max(c,d) < Math.Min(a,b);

            for (int i = 0; i < profile.Count; i++)
            {
                var b = profile[i];
                if (b.X <= 0f || !float.IsFinite(b.X) || !float.IsFinite(b.Y))
                    throw new ArgumentException("Open lathe requires positive finite radii and finite heights.", nameof(profile));
                if (i == 0) continue;
                var a = profile[i-1];
                if (a.Equals(b))
                    throw new ArgumentException("Zero-length open lathe segment.", nameof(profile));
                if (i >= 2)
                {
                    var previous = profile[i-2];
                    if (Turn(previous,a,b) == 0 && (previous.X-(double)a.X)*(b.X-(double)a.X) +
                        (previous.Y-(double)a.Y)*(b.Y-(double)a.Y) > 0)
                        throw new ArgumentException("Open lathe doubles back on itself.", nameof(profile));
                }
                for (int j = 1; j < i-1; j++)
                {
                    var c = profile[j-1];
                    var d = profile[j];
                    if (Separate(a.X,b.X,c.X,d.X) || Separate(a.Y,b.Y,c.Y,d.Y)) continue;
                    if (Turn(a,b,c)*Turn(a,b,d) <= 0 && Turn(c,d,a)*Turn(c,d,b) <= 0)
                        throw new ArgumentException("Open lathe meridian intersects itself.", nameof(profile));
                }
            }
        }

        private static int GetLatheHash(
            IList<ForgeVector2> profile,
            int                  radialSegments,
            bool                 smoothNormals,
            int                  smoothing,
            bool                 openShell)
        {
            int hash = (GetProfileHash(profile, 0f, 0f, 1, smoothing) * 397) ^ radialSegments;
            hash = (hash * 397) ^ smoothNormals.GetHashCode();
            return (hash * 397) ^ openShell.GetHashCode();
        }

        private static void ValidateLoftSections(IList<ShapeProfileSection> sections)
        {
            if (sections == null)
                throw new ArgumentNullException(nameof(sections));

            if (sections.Count < 2)
                throw new ArgumentException("Profile lofts require at least two sections.", nameof(sections));

            float previousZ = float.NegativeInfinity;
            foreach (ShapeProfileSection section in sections)
            {
                if (section == null)
                    throw new ArgumentException("Profile loft sections cannot contain null entries.", nameof(sections));

                if (section.Scale.X <= 0f || section.Scale.Y <= 0f)
                    throw new ArgumentOutOfRangeException(nameof(sections), "Profile loft section scales must be positive.");

                if (section.Z <= previousZ)
                    throw new ArgumentException("Profile loft sections must be ordered by increasing depth.", nameof(sections));

                previousZ = section.Z;
            }
        }

        private static int GetProfileHash(
            IList<ForgeVector2> profile,
            float                depth,
            float                bevel,
            int                  bevelSegments,
            int                  smoothing)
        {
            int hash = (depth.GetHashCode() * 397) ^ bevel.GetHashCode();
            hash     = (hash * 397) ^ bevelSegments;
            hash     = (hash * 397) ^ smoothing;
            for (int index = 0; index < profile.Count; index++)
                hash = (hash * 397) ^ profile[index].GetHashCode();

            return hash;
        }

        private static ForgeVector2[] CopyProfile(IList<ForgeVector2> profile)
        {
            ForgeVector2[] points = new ForgeVector2[profile.Count];
            for (int index = 0; index < profile.Count; index++)
                points[index] = profile[index];

            return points;
        }

        private static void ValidateSmoothing(int smoothing)
        {
            if (smoothing < 0 || smoothing > 4)
                throw new ArgumentOutOfRangeException(nameof(smoothing));
        }

        private static int GetLoftHash(
            IList<ForgeVector2>       profile,
            IList<ShapeProfileSection> sections,
            int                        subdivisions,
            bool                       smoothNormals,
            int                        smoothing)
        {
            int hash = (GetProfileHash(profile, 0f, 0f, 1, smoothing) * 397) ^ subdivisions;
            hash     = (hash * 397) ^ smoothNormals.GetHashCode();
            foreach (ShapeProfileSection section in sections)
            {
                hash = (hash * 397) ^ section.Z.GetHashCode();
                hash = (hash * 397) ^ section.Scale.GetHashCode();
                hash = (hash * 397) ^ section.Offset.GetHashCode();
            }

            return hash;
        }

        private static LoftSection[] CopySections(IList<ShapeProfileSection> sections)
        {
            LoftSection[] result = new LoftSection[sections.Count];
            for (int index = 0; index < sections.Count; index++)
            {
                ShapeProfileSection section = sections[index];
                result[index] = new(
                    section.Z,
                    section.Scale.X,
                    section.Scale.Y,
                    section.Offset.X,
                    section.Offset.Y);
            }

            return result;
        }

        private static int GetCageHash(
            IList<ShapeProfileCageSection> sections,
            int                             subdivisions,
            bool                            smoothNormals,
            int                             smoothing)
        {
            int hash = (subdivisions * 397) ^ smoothNormals.GetHashCode();
            hash     = (hash * 397) ^ smoothing;
            foreach (ShapeProfileCageSection section in sections)
            {
                hash = (hash * 397) ^ section.Z.GetHashCode();
                foreach (ForgeVector2 point in section.Profile)
                    hash = (hash * 397) ^ point.GetHashCode();
            }

            return hash;
        }

        private static CageSection[] CopyCageSections(IList<ShapeProfileCageSection> sections)
        {
            CageSection[] result = new CageSection[sections.Count];
            for (int index = 0; index < sections.Count; index++)
                result[index] = new(sections[index].Z, CopyProfile(sections[index].Profile));

            return result;
        }

        private static Mesh GetOrCreate(MeshKey key, Func<Mesh> create)
        {
            if (Meshes.TryGetValue(key, out Mesh mesh))
            {
                if (mesh != null)
                    return mesh;

                Meshes.Remove(key);
            }

            mesh = create();
            Meshes.Add(key, mesh);
            UnityResourceCache.Retain(mesh, () =>
            {
                if (Meshes.TryGetValue(key, out var cached) && ReferenceEquals(cached, mesh))
                    Meshes.Remove(key);
            });
            return mesh;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            Meshes.Clear();
            ProfileMeshes.Clear();
            LoftMeshes.Clear();
            LatheMeshes.Clear();
            CageMeshes.Clear();
        }

        private readonly struct MeshKey : IEquatable<MeshKey>
        {
            private readonly string type;
            private readonly float  first;
            private readonly float  second;
            private readonly float  third;
            private readonly float  fourth;

            public MeshKey(string type, float first, float second, float third, float fourth)
            {
                this.type   = type;
                this.first  = first;
                this.second = second;
                this.third  = third;
                this.fourth = fourth;
            }

            public bool Equals(MeshKey other)
            {
                return string.Equals(type, other.type, StringComparison.Ordinal) &&
                       first.Equals(other.first) &&
                       second.Equals(other.second) &&
                       third.Equals(other.third) &&
                       fourth.Equals(other.fourth);
            }

            public override bool Equals(object obj)
            {
                return obj is MeshKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = StringComparer.Ordinal.GetHashCode(type);
                    hash = (hash * 397) ^ first.GetHashCode();
                    hash = (hash * 397) ^ second.GetHashCode();
                    hash = (hash * 397) ^ third.GetHashCode();
                    return (hash * 397) ^ fourth.GetHashCode();
                }
            }
        }

        /// <summary>
        /// Owns an immutable profile snapshot so cache keys cannot change after insertion.
        /// </summary>
        private sealed class ProfileMeshEntry
        {
            private readonly float depth;
            private readonly float bevel;
            private readonly int   bevelSegments;
            private readonly int   smoothing;

            public ProfileMeshEntry(
                ForgeVector2[] points,
                float          depth,
                float          bevel,
                int            bevelSegments,
                int            smoothing,
                Mesh           mesh)
            {
                this.depth         = depth;
                this.bevel         = bevel;
                this.bevelSegments = bevelSegments;
                this.smoothing     = smoothing;
                Points             = points;
                Mesh               = mesh;
            }

            public ForgeVector2[] Points { get; }

            public Mesh Mesh { get; }

            public bool Matches(
                IList<ForgeVector2> profile,
                float                candidateDepth,
                float                candidateBevel,
                int                  candidateBevelSegments,
                int                  candidateSmoothing)
            {
                if (!depth.Equals(candidateDepth) ||
                    !bevel.Equals(candidateBevel) ||
                    bevelSegments != candidateBevelSegments ||
                    smoothing != candidateSmoothing ||
                    Points.Length != profile.Count)
                    return false;

                for (int index = 0; index < Points.Length; index++)
                {
                    if (!Points[index].Equals(profile[index]))
                        return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Owns immutable profile-loft data and its generated Unity mesh.
        /// </summary>
        private sealed class LoftMeshEntry
        {
            private readonly LoftSection[] sections;
            private readonly int           subdivisions;
            private readonly bool          smoothNormals;
            private readonly int           smoothing;

            public LoftMeshEntry(
                ForgeVector2[] points,
                LoftSection[] sections,
                int           subdivisions,
                bool          smoothNormals,
                int           smoothing,
                Mesh          mesh)
            {
                Points              = points;
                this.sections       = sections;
                this.subdivisions   = subdivisions;
                this.smoothNormals  = smoothNormals;
                this.smoothing      = smoothing;
                Mesh                = mesh;
            }

            public ForgeVector2[] Points { get; }

            public Mesh Mesh { get; }

            public bool Matches(
                IList<ForgeVector2>       profile,
                IList<ShapeProfileSection> candidateSections,
                int                        candidateSubdivisions,
                bool                       candidateSmoothNormals,
                int                        candidateSmoothing)
            {
                if (Points.Length != profile.Count ||
                    sections.Length != candidateSections.Count ||
                    subdivisions != candidateSubdivisions ||
                    smoothNormals != candidateSmoothNormals)
                    return false;

                if (smoothing != candidateSmoothing)
                    return false;

                for (int index = 0; index < Points.Length; index++)
                {
                    if (!Points[index].Equals(profile[index]))
                        return false;
                }

                for (int index = 0; index < sections.Length; index++)
                {
                    if (!sections[index].Matches(candidateSections[index]))
                        return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Owns immutable lathe-profile data and its generated Unity mesh.
        /// </summary>
        private sealed class LatheMeshEntry
        {
            private readonly int  radialSegments;
            private readonly bool smoothNormals;
            private readonly int  smoothing;
            private readonly bool openShell;

            public LatheMeshEntry(
                ForgeVector2[] points,
                int            radialSegments,
                bool           smoothNormals,
                int            smoothing,
                bool           openShell,
                Mesh           mesh)
            {
                Points              = points;
                this.radialSegments = radialSegments;
                this.smoothNormals  = smoothNormals;
                this.smoothing      = smoothing;
                this.openShell      = openShell;
                Mesh                = mesh;
            }

            public ForgeVector2[] Points { get; }

            public Mesh Mesh { get; }

            public bool Matches(
                IList<ForgeVector2> profile,
                int                  candidateRadialSegments,
                bool                 candidateSmoothNormals,
                int                  candidateSmoothing,
                bool                 candidateOpenShell)
            {
                if (Points.Length != profile.Count ||
                    radialSegments != candidateRadialSegments ||
                    smoothNormals != candidateSmoothNormals ||
                    smoothing != candidateSmoothing ||
                    openShell != candidateOpenShell)
                    return false;

                for (int index = 0; index < Points.Length; index++)
                {
                    if (!Points[index].Equals(profile[index]))
                        return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Owns immutable profile-cage data and its generated Unity mesh.
        /// </summary>
        private sealed class CageMeshEntry
        {
            private readonly CageSection[] sections;
            private readonly int           subdivisions;
            private readonly bool          smoothNormals;
            private readonly int           smoothing;

            public CageMeshEntry(
                CageSection[] sections,
                int           subdivisions,
                bool          smoothNormals,
                int           smoothing,
                Mesh          mesh)
            {
                this.sections      = sections;
                this.subdivisions  = subdivisions;
                this.smoothNormals = smoothNormals;
                this.smoothing     = smoothing;
                Mesh               = mesh;
            }

            public Mesh Mesh { get; }

            public bool Matches(
                IList<ShapeProfileCageSection> candidateSections,
                int                             candidateSubdivisions,
                bool                            candidateSmoothNormals,
                int                             candidateSmoothing)
            {
                if (sections.Length != candidateSections.Count ||
                    subdivisions != candidateSubdivisions ||
                    smoothNormals != candidateSmoothNormals ||
                    smoothing != candidateSmoothing)
                    return false;

                for (int sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
                {
                    if (!sections[sectionIndex].Matches(candidateSections[sectionIndex]))
                        return false;
                }

                return true;
            }
        }
    }
}
