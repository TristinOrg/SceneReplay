using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterBuilderTests
    {
        private GameObject root;

        [TearDown]
        public void Release() => UnityCharacterBuilder.Dispose(root);

        [TestCase(1.76f,1)]
        [TestCase(1.4f,0.75f)]
        [TestCase(2.2f,1.4f)]
        public void SizedHumanoidHasCompleteWeightedBindPose(float height,float build)
        {
            root=UnityCharacterBuilder.Create(new JObject { ["height"]=height,["build"]=build });
            Assert.IsNull(root.GetComponent<UnityShapeModel>());
            var animator=root.GetComponent<Animator>();
            Assert.IsTrue(animator.avatar.isValid && animator.avatar.isHuman);
            var parts=root.GetComponentsInChildren<SkinnedMeshRenderer>();
            Assert.Greater(parts.Length,8);
            var joints=parts[0].bones;
            Assert.AreEqual(17,joints.Distinct().Count());
            foreach (var bone in joints)
                Assert.AreSame(bone,animator.GetBoneTransform((HumanBodyBones)Enum.Parse(typeof(HumanBodyBones),bone.name)));
            float minY=float.PositiveInfinity, maxY=float.NegativeInfinity;
            var influences=new int[joints.Length];
            var blends=new int[joints.Length];
            foreach (var part in parts)
            {
                CollectionAssert.AreEqual(joints,part.bones);
                Assert.AreEqual(1,part.sharedMaterials.Length);
                var mesh=part.sharedMesh;
                Assert.AreEqual(mesh.vertexCount,mesh.uv.Length);
                Assert.AreEqual(mesh.vertexCount,mesh.boneWeights.Length);
                Assert.AreEqual(17,mesh.bindposes.Length);
                var matrices=mesh.bindposes;
                for (int i=0;i<joints.Length;i++)
                {
                    var m=joints[i].localToWorldMatrix*matrices[i];
                    Assert.Less((m.MultiplyPoint3x4(Vector3.one)-Vector3.one).magnitude,0.0001f);
                }
                foreach (var w in mesh.boneWeights)
                {
                    Assert.AreEqual(1,w.weight0+w.weight1+w.weight2+w.weight3,0.0001f);
                    influences[w.boneIndex0]++;
                    if (w.weight1>0.01f) { blends[w.boneIndex0]++; blends[w.boneIndex1]++; }
                }
                var p=mesh.vertices;
                var indices=mesh.triangles;
                for (int i=0;i<indices.Length;i+=3)
                {
                    var a=p[indices[i]];
                    float area=Vector3.Cross(p[indices[i+1]]-a,p[indices[i+2]]-a).sqrMagnitude;
                    if (!float.IsFinite(area) || area<=0) Assert.Fail("Degenerate face in "+part.name);
                }
                minY=Mathf.Min(minY,mesh.bounds.min.y);
                maxY=Mathf.Max(maxY,mesh.bounds.max.y);
            }
            Assert.AreEqual(0,minY,0.0001f);
            Assert.AreEqual(height,maxY,0.0001f);
            Assert.IsTrue(influences.All(n=>n>0));
            Assert.IsTrue(blends.All(n=>n>0));
        }

        private SkinnedMeshRenderer Part(string name) => root.transform.Find(name).GetComponent<SkinnedMeshRenderer>();

        private static float Displacement(SkinnedMeshRenderer renderer,Action change)
        {
            var mesh=new Mesh();
            try
            {
                renderer.BakeMesh(mesh);
                var before=mesh.vertices;
                change();
                renderer.BakeMesh(mesh);
                return mesh.vertices.Select((p,i)=>(p-before[i]).magnitude).Max();
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [TestCase("Mouth","Smile")]
        [TestCase("Face","Blink")]
        public void FacialExpressionsDeformBakedVertices(string region,string expression)
        {
            root=UnityCharacterBuilder.Create(null);
            var renderer=Part(region);
            int channel=renderer.sharedMesh.GetBlendShapeIndex(expression);
            Assert.GreaterOrEqual(channel,0);
            Assert.Greater(Displacement(renderer,()=>renderer.SetBlendShapeWeight(channel,100)),0.005f);
        }

        [Test]
        public void JointRotationMovesSkinnedHandWithoutAffectingBoots()
        {
            root=UnityCharacterBuilder.Create(null);
            var elbow=root.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.LeftLowerArm);
            Assert.Greater(Displacement(Part("Skin"),()=>elbow.localRotation=Quaternion.Euler(0,0,30)),0.1f);
            Assert.Less(Displacement(Part("Boots"),()=>elbow.localRotation=Quaternion.identity),0.0001f);
        }

        [TestCase("{'height':0}")]
        [TestCase("{'build':2}")]
        [TestCase("{'jacketColor':'not-a-color'}")]
        [TestCase("{'customMesh':true}")]
        public void InvalidOptionsLeaveNoSceneObjects(string json)
        {
            int before=UnityEngine.SceneManagement.SceneManager.GetActiveScene().rootCount;
            Assert.Throws<ArgumentException>(()=>UnityCharacterBuilder.Create(JObject.Parse(json)));
            Assert.AreEqual(before,UnityEngine.SceneManagement.SceneManager.GetActiveScene().rootCount);
        }

        [Test]
        public void DisposeIsIdempotentAndReleasesOnlyOwnedResources()
        {
            root=UnityCharacterBuilder.Create(JObject.Parse("{'jacketColor':'#4F1B80'}"));
            var part=Part("Jacket");
            var mesh=part.sharedMesh;
            var material=part.sharedMaterial;
            var avatar=root.GetComponent<Animator>().avatar;
            var unrelated=new GameObject("Unrelated");
            try
            {
                UnityCharacterBuilder.Dispose(unrelated);
                UnityCharacterBuilder.Dispose(root);
                UnityCharacterBuilder.Dispose(root);
                Assert.IsTrue(unrelated!=null);
                Assert.IsTrue(root==null && mesh==null && material==null && avatar==null);
            }
            finally { Object.DestroyImmediate(unrelated); }
        }
    }
}
