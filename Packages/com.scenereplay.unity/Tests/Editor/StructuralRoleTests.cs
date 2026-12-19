using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class StructuralRoleTests
    {
        [TestCase(PrimitiveType.Cylinder,0f,"mechanical.shaft","mechanical.flange")]
        [TestCase(PrimitiveType.Cylinder,0.2f,"geometry.post","geometry.panel")]
        [TestCase(PrimitiveType.Cube,0f,"building.wall","building.floor")]
        public void ClassifiesByContactAndShape(PrimitiveType type,float offset,string first,string second)
        {
            var root = GameObject.CreatePrimitive(type);
            var mesh = new Mesh();
            try
            {
                var filter = root.GetComponent<MeshFilter>();
                CombineInstance Part(Vector3 center, Vector3 size) => new CombineInstance {
                    mesh=filter.sharedMesh,transform=Matrix4x4.TRS(center,Quaternion.identity,size) };
                bool round = type==PrimitiveType.Cylinder;
                mesh.CombineMeshes(new[] {
                    Part(new Vector3(offset,1,0),round ? new Vector3(0.5f,1,0.5f) : new Vector3(3,2,0.15f)),
                    Part(new Vector3(0,-0.1f,0),round ? new Vector3(1,0.1f,1) : new Vector3(4,0.2f,4)) });
                filter.sharedMesh = mesh;
                var roles = UnityMeshRegions.Inspect(root)["regions"].Select(r=>(string)r["role"]);
                CollectionAssert.AreEquivalent(new[] {first,second},roles);
            }
            finally { Object.DestroyImmediate(mesh); Object.DestroyImmediate(root); }
        }
    }
}
