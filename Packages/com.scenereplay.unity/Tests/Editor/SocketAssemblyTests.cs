using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class SocketAssemblyTests
    {
        private GameObject root;
        private Transform socket,arm,plug,end,tip;
        private JObject request;

        private Transform Add(string name,Vector3 point,Transform parent=null)
        {
            var t=new GameObject(name).transform;
            t.SetParent(parent??root.transform,false);
            t.localPosition=point;
            return t;
        }

        private static string Id(Transform t)=>"unity:"+t.GetInstanceID();
        [SetUp]
        public void Setup()
        {
            root=new GameObject("Workshop");
            socket=Add("Socket",Vector3.right);
            socket.rotation=Quaternion.Euler(15,70,0);
            arm=Add("Arm",Vector3.left);
            plug=Add("Plug",Vector3.up,arm);
            end=Add("End",Vector3.down,arm);
            tip=Add("Tip",Vector3.back);
            request=new JObject { ["links"]=new JArray(
                new JObject { ["moving"]=Id(arm),["plug"]=Id(plug),["socket"]=Id(socket),["gap"]=0.2f,["twist"]=30 },
                new JObject { ["moving"]=Id(tip),["plug"]=Id(tip),["socket"]=Id(end) }) };
        }
        [TearDown] public void TearDown()=>Object.DestroyImmediate(root);

        private string Preview()=>(string)UnitySocketAssembly.Run(root,request)["ticket"];

        [Test]
        public void CarriesSocketAcrossChainAndUndoesBothParts()
        {
            var ticket=Preview();
            Assert.AreEqual(Vector3.left,arm.position);
            Assert.AreEqual(2,UnityEditPreview.Apply(root,ticket));
            Assert.Less(Vector3.Distance(plug.position,socket.position+socket.forward*0.2f),1e-5);
            Assert.Less(Vector3.Distance(end.position,tip.position),1e-5);
            Assert.Less(Vector3.Dot(end.forward,tip.forward),-.9999f);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.left,arm.position);
            Assert.AreEqual(Vector3.back,tip.position);
        }

        [Test]
        public void RejectsStaleSocketCircularAndOversizedTravel()
        {
            var ticket=Preview();
            socket.position+=Vector3.right;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
            request["maxDistance"]=0.01;
            Assert.Throws<ArgumentException>(()=>Preview());
            request.Remove("maxDistance");
            request["links"][0]["socket"]=Id(tip);
            Assert.Throws<ArgumentException>(()=>Preview());
            Assert.AreEqual(Vector3.left,arm.position);
        }
    }
}
