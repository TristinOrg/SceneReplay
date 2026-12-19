using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterStampTests
    {
        [Test]
        public void PreviewDetectsMorphDeltasWeightsBoneOrderAndBindPose()
        {
            var root=new GameObject("Character");
            var mesh=new Mesh();
            try
            {
                var a=new GameObject("A").transform;
                var b=new GameObject("B").transform;
                a.SetParent(root.transform);
                b.SetParent(root.transform);
                mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up};
                mesh.triangles=new[]{0,1,2};
                mesh.bindposes=new[]{Matrix4x4.identity,Matrix4x4.identity};
                var w=new BoneWeight { weight0=1 };
                mesh.boneWeights=new[]{w,w,w};
                void Morph(float size)=>mesh.AddBlendShapeFrame("Blink",100,
                    new[]{Vector3.zero,Vector3.zero,Vector3.up*size},null,null);
                Morph(0.1f);
                var skin=root.AddComponent<SkinnedMeshRenderer>();
                skin.bones=new[]{a,b};
                skin.sharedMesh=mesh;
                string Stamp()=>UnitySelectionStamp.Capture(root);
                var initial=Stamp();
                Assert.AreEqual(initial,Stamp());
                skin.SetBlendShapeWeight(0,35);
                Assert.AreNotEqual(initial,Stamp());
                skin.SetBlendShapeWeight(0,0);
                skin.bones=new[]{b,a};
                Assert.AreNotEqual(initial,Stamp());
                skin.bones=new[]{a,b};
                Assert.AreEqual(initial,Stamp());
                mesh.ClearBlendShapes();
                Morph(0.2f);
                Assert.AreNotEqual(initial,Stamp());
                var second=Stamp();
                mesh.bindposes=new[]{Matrix4x4.Translate(Vector3.right),Matrix4x4.identity};
                Assert.AreNotEqual(second,Stamp());
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
