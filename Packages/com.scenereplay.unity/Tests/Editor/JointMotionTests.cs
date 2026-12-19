using System;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public class JointMotionTests
    {
        private GameObject root;
        private Transform moving;
        private JObject request;

        [SetUp]
        public void Setup()
        {
            root=new GameObject("Assembly");
            moving=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            moving.SetParent(root.transform);
            moving.position=Vector3.right;
            moving.localScale=Vector3.one*0.3f;
            request=new JObject { ["kind"]="hinge", ["axis"]=new JArray(0,0,1),
                ["value"]=90, ["min"]=-90, ["max"]=90,
                ["moving"]="unity:"+moving.GetInstanceID(), ["reference"]="unity:"+root.transform.GetInstanceID() };
        }

        [TearDown]
        public void Cleanup()=>UnityEngine.Object.DestroyImmediate(root);

        private string Preview()=>(string)UnityJointMotion.Preview(root,request.ToString())["ticket"];

        [Test]
        public void HingeRotatesAroundAnchorAndUndoes()
        {
            string ticket=Preview();
            Assert.AreEqual(Vector3.right,moving.position);
            UnityEditPreview.Apply(root,ticket);
            Assert.Less(Vector3.Distance(Vector3.up,moving.position),0.0001f);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.right,moving.position);
        }

        [Test]
        public void SliderChecksMidStrokeAndLimitsBeforeChangingScene()
        {
            request["kind"]="slider";
            request["value"]=2;
            request["max"]=1;
            Assert.Throws<ArgumentException>(()=>Preview());
            request["max"]=2;
            string ticket=Preview();
            var obstacle=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
            obstacle.SetParent(root.transform);
            obstacle.position=new Vector3(1.08f,0.06f,1);
            obstacle.localScale=Vector3.one*0.4f;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
            Assert.Throws<InvalidOperationException>(()=>Preview());
            Assert.AreEqual(Vector3.right,moving.position);
            obstacle.position=Vector3.up*4;
            UnityEditPreview.Apply(root,Preview());
            Assert.AreEqual(new Vector3(1,0,2),moving.position);
        }
    }
}
