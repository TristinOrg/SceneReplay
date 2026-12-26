using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class HeadProportionTests
    {
        [TestCase(3.5f)]
        [TestCase(5f)]
        public void FitsBakedHeadAndPreservesCollar(float heads)
        {
            var root=UnityCharacterBuilder.Create(null);
            var selection=Selection.objects;
            try
            {
                var head=root.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
                var initial=head.localScale;
                var position=head.position;
                var command=new JObject { ["mode"]="character",["action"]="preview",
                    ["edits"]=new JArray(new JObject { ["kind"]="headRatio",["heads"]=heads }) };
                var plan=UnityModelAgent.Run(root,command.ToString());
                Assert.AreEqual(initial,head.localScale);
                var result=UnityModelAgent.Run(root,"{'mode':'character','action':'apply','ticket':'"+plan["ticket"]+"'}");
                Assert.AreEqual(heads,(float)result["changes"][0]["after"],.02);
                Assert.Less(Mathf.Abs((float)result["changes"][0]["chinDrift"]),.002);
                Assert.Greater((int)result["verification"]["movedVertices"],40);
                Undo.PerformUndo();
                Assert.AreEqual(initial,head.localScale);
                Assert.AreEqual(position,head.position);
            }
            finally { Selection.objects=selection; UnityCharacterBuilder.Dispose(root); }
        }

        [Test]
        public void WardrobeRequiresMatchingAuthoredChannels()
        {
            var root=new GameObject("Wardrobe");
            var mesh=new Mesh();
            var selection=Selection.objects;
            try
            {
                mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up};
                mesh.triangles=new[]{0,1,2};
                mesh.AddBlendShapeFrame("Width",100,new[]{Vector3.zero,Vector3.right,Vector3.zero},null,null);
                SkinnedMeshRenderer Add(string name)
                {
                    var go=new GameObject(name);
                    go.transform.SetParent(root.transform);
                    var s=go.AddComponent<SkinnedMeshRenderer>();
                    s.sharedMesh=mesh;
                    return s;
                }
                var body=Add("Body");
                const string request="{'mode':'character','action':'edit','edits':[{'kind':'wardrobe','name':'Width','weight':30}]}";
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,request));
                var shirt=Add("Shirt");
                UnityModelAgent.Run(root,request);
                Assert.AreEqual(30,shirt.GetBlendShapeWeight(0));
                Assert.AreEqual(30,body.GetBlendShapeWeight(0));
                Undo.PerformUndo();
                Assert.AreEqual(0,shirt.GetBlendShapeWeight(0));
                Assert.AreEqual(0,body.GetBlendShapeWeight(0));
            }
            finally { Selection.objects=selection; Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }
    }
}
