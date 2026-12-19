using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using Unity.Collections;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterSkinTests
    {
        private GameObject root;
        private Mesh mesh;

        [SetUp]
        public void SetUp()
        {
            root=new GameObject("Character");
            mesh=new Mesh {
                vertices=new[] { Vector3.zero,Vector3.right,Vector3.up },
                triangles=new[] { 0,1,2 }
            };
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private SkinnedMeshRenderer Renderer()
        {
            var go=new GameObject("Body");
            go.transform.SetParent(root.transform,false);
            var renderer=go.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh=mesh;
            return renderer;
        }

        private SkinnedMeshRenderer Weighted()
        {
            var bones=Enumerable.Range(0,5).Select(i=>{
                var joint=new GameObject("joint"+i).transform;
                joint.SetParent(root.transform,false);
                joint.localPosition=Vector3.right*i;
                return joint;
            }).ToArray();
            mesh.bindposes=bones.Select(t=>t.worldToLocalMatrix).ToArray();
            using var counts=new NativeArray<byte>(new byte[] { 5,1,1 },Allocator.Temp);
            using var weights=new NativeArray<BoneWeight1>(new[] { 0.35f,0.25f,0.20f,0.15f,0.05f,1f,1f }
                .Select((weight,i)=>new BoneWeight1 { boneIndex=i%5,weight=weight }).ToArray(),Allocator.Temp);
            mesh.SetBoneWeights(counts,weights);
            var renderer=Renderer();
            renderer.bones=bones;
            renderer.rootBone=root.transform;
            return renderer;
        }

        [Test]
        public void EmptySelectionHasNoSkinErrorsButMissingMeshIsReported()
        {
            var report=UnityCharacterSkin.Analyze(root);
            Assert.IsTrue((bool)report["valid"]);
            Assert.AreEqual(0,report["skins"].Count());
            Renderer().sharedMesh=null;
            report=UnityCharacterSkin.Analyze(root);
            Assert.IsFalse((bool)report["valid"]);
            StringAssert.Contains("missing mesh",report["skins"][0]["issues"].ToString());
        }

        [Test]
        public void BlendOnlyMeshIncludesNeutralFrameRangeAndIndependentLiveWeights()
        {
            var changes=new[] { Vector3.forward,Vector3.zero,Vector3.zero };
            mesh.AddBlendShapeFrame("Blink",25,changes,null,null);
            mesh.AddBlendShapeFrame("Blink",80,changes,null,null);
            var first=Renderer();
            var second=Renderer();
            second.name="Face";
            first.SetBlendShapeWeight(0,50);
            second.SetBlendShapeWeight(0,10);
            second.gameObject.SetActive(false);
            var report=UnityCharacterSkin.Analyze(root);
            Assert.IsTrue((bool)report["valid"],report.ToString());
            var skins=report["skins"];
            Assert.AreEqual(2,skins.Count());
            var blink=skins[0]["blendShapes"][0];
            Assert.AreEqual("Blink",(string)blink["name"]);
            Assert.AreEqual(50,(float)blink["weight"]);
            Assert.AreEqual(0,(float)blink["min"]);
            Assert.AreEqual(80,(float)blink["max"]);
            Assert.AreEqual(25,(float)blink["frameWeights"][0]);
            Assert.AreEqual("Face",(string)skins[1]["path"]);
            Assert.AreEqual(10,(float)skins[1]["blendShapes"][0]["weight"]);
            Assert.AreEqual(50,first.GetBlendShapeWeight(0));
            Assert.AreSame(mesh,second.sharedMesh);
            Assert.IsFalse(second.gameObject.activeSelf);
        }

        [Test]
        public void ReadsAllInfluencesAndBindPoseWithoutTruncationOrMutation()
        {
            var renderer=Weighted();
            var report=UnityCharacterSkin.Analyze(root);
            Assert.IsTrue((bool)report["valid"],report.ToString());
            var skin=report["skins"][0];
            Assert.AreEqual(5,(int)skin["bindPoseCount"]);
            Assert.AreEqual("joint4",(string)skin["bones"][4]["path"]);
            Assert.AreEqual(-4,(float)skin["bones"][4]["bindPose"][3]);
            Assert.AreEqual(7,(int)skin["weights"]["influences"]);
            Assert.AreEqual(5,(int)skin["weights"]["maxInfluences"]);
            Assert.AreEqual(1,(int)skin["weights"]["overFourVertices"]);
            Assert.AreEqual(0,(int)skin["weights"]["invalidIndices"]);
            Assert.AreSame(mesh,renderer.sharedMesh);
            Assert.AreEqual(7,mesh.GetAllBoneWeights().Length);
        }

        [Test]
        public void FifthInfluenceOutsideShortenedPaletteCannotHideBehindFourValidWeights()
        {
            var renderer=Weighted();
            renderer.bones=renderer.bones.Take(4).ToArray();
            var report=UnityCharacterSkin.Analyze(root);
            Assert.IsFalse((bool)report["valid"]);
            var skin=report["skins"][0];
            Assert.AreEqual(1,(int)skin["weights"]["invalidIndices"]);
            StringAssert.Contains("counts differ",skin["issues"].ToString());
        }

        [Test]
        public void SelectingTheRendererAloneDoesNotAdmitExternalBones()
        {
            var renderer=Weighted();
            var report=UnityCharacterSkin.Analyze(renderer.gameObject);
            Assert.IsFalse((bool)report["valid"]);
            var skin=report["skins"][0];
            StringAssert.Contains("outside selection",skin["issues"].ToString());
            Assert.IsNull(skin["bones"][0]["id"]);
        }

        [Test]
        public void RejectsSingularBindMatrices()
        {
            Weighted();
            var poses=mesh.bindposes;
            poses[1]=Matrix4x4.Scale(new Vector3(0,1,1));
            mesh.bindposes=poses;
            var report=UnityCharacterSkin.Analyze(root);
            Assert.IsFalse((bool)report["valid"]);
            StringAssert.Contains("invalid bind pose 1",report["skins"][0]["issues"].ToString());
        }
    }
}
