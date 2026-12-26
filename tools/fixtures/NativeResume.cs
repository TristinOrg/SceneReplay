using System;
using System.IO;
using System.Security.Cryptography;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

public static class NativeResume
{
    private sealed class Bookmark
    {
        public string Root;
        public string Part;
        public string Fingerprint;
    }

    public static string Remember(GameObject root, Transform part)
    {
        if (!ValidRoot(root) || !part) return null;
        var fingerprint = Fingerprint(root.transform, part);
        if (fingerprint == null) return null;
        return JsonConvert.SerializeObject(new Bookmark
        {
            Root = GlobalObjectId.GetGlobalObjectIdSlow(root).ToString(),
            Part = GlobalObjectId.GetGlobalObjectIdSlow(part).ToString(),
            Fingerprint = fingerprint
        });
    }

    public static Transform Resolve(GameObject root, string record)
    {
        if (!ValidRoot(root) || string.IsNullOrWhiteSpace(record)) return null;
        Bookmark saved;
        try { saved = JsonConvert.DeserializeObject<Bookmark>(record); }
        catch (JsonException) { return null; }

        if (saved == null || saved.Root != GlobalObjectId.GetGlobalObjectIdSlow(root).ToString()
            || string.IsNullOrEmpty(saved.Fingerprint) || !GlobalObjectId.TryParse(saved.Part, out var id))
            return null;

        var part = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Transform;
        return part && Fingerprint(root.transform, part) == saved.Fingerprint ? part : null;
    }

    private static bool ValidRoot(GameObject root) =>
        root && root.scene.isLoaded && !string.IsNullOrEmpty(root.scene.path);

    private static string Fingerprint(Transform root, Transform part)
    {
        if (!part.IsChildOf(root) || !part.TryGetComponent<MeshFilter>(out var filter)) return null;
        var mesh = filter.sharedMesh;
        if (!mesh || !mesh.isReadable) return null;

        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(stream);

        // Local values avoid world-space rounding when the entire assembly moves.
        Write(writer, root.localScale);
        for (var t = part; t != root; t = t.parent)
        {
            writer.Write(true);
            Write(writer, t.localPosition);
            var q = t.localRotation;
            writer.Write(q.x);
            writer.Write(q.y);
            writer.Write(q.z);
            writer.Write(q.w);
            Write(writer, t.localScale);
        }
        writer.Write(false);

        writer.Write(mesh.vertexCount);
        foreach (var vertex in mesh.vertices) Write(writer, vertex);
        writer.Write(mesh.subMeshCount);
        for (int i = 0; i < mesh.subMeshCount; i++)
        {
            if (mesh.GetTopology(i) != MeshTopology.Triangles) return null;
            var indices = mesh.GetTriangles(i);
            writer.Write(indices.Length);
            foreach (var index in indices) writer.Write(index);
        }

        foreach (var collider in part.GetComponents<Collider>())
        {
            writer.Write(collider.enabled);
            writer.Write(collider.isTrigger);
            switch (collider)
            {
                case BoxCollider box:
                    writer.Write("box");
                    Write(writer, box.center);
                    Write(writer, box.size);
                    break;
                case SphereCollider sphere:
                    writer.Write("sphere");
                    Write(writer, sphere.center);
                    writer.Write(sphere.radius);
                    break;
                case CapsuleCollider capsule:
                    writer.Write("capsule");
                    Write(writer, capsule.center);
                    writer.Write(capsule.radius);
                    writer.Write(capsule.height);
                    writer.Write(capsule.direction);
                    break;
                default:
                    return null;
            }
        }

        stream.FlushFinalBlock();
        return Convert.ToBase64String(hash.Hash);
    }

    private static void Write(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.x);
        writer.Write(value.y);
        writer.Write(value.z);
    }
}
