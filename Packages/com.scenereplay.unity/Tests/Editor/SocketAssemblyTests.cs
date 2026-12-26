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

        private static void Bind(GameObject source,params (Transform part,string role)[] roles)
        {
            UnityNativeBinding.Bind(source);
            var model=source.GetComponent<UnityShapeModel>();
            var data=new JObject();
            foreach (var entry in roles)
            {
                Assert.IsTrue(model.TryGetNodeId(entry.part,out var id));
                data[id]=entry.role;
            }
            UnityPartRecognition.Annotate(source,data.ToString());
        }

        private JObject Recipe()
        {
            Bind(root,(socket,"unit.mount"),(arm,"drive.body"),(plug,"drive.plug"),
                (end,"drive.output"),(tip,"unit.coupler"));
            request["maxDistance"]=7;
            var plan=UnitySocketAssembly.Run(root,request);
            var recipe=(JObject)plan["recipe"];
            Assert.AreEqual("assemble",(string)recipe["mode"]);
            Assert.AreEqual(7,(float)recipe["maxDistance"]);
            StringAssert.DoesNotContain("unity:",recipe.ToString());
            StringAssert.DoesNotContain("part:",recipe.ToString());
            Assert.AreEqual(2,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            return recipe;
        }

        [Test]
        public void RequiresUniqueExplicitRolesAndRejectsStaleAssignments()
        {
            Assert.IsNull(UnitySocketAssembly.Run(root,request)["recipe"]);
            var recipe=Recipe();
            string json=recipe.ToString();
            var preview=UnityModelAgent.Run(root,json);
            Bind(root,(tip,"unit.mount"));
            var stamp=UnitySelectionStamp.Capture(root);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)preview["ticket"]));
            StringAssert.Contains("unit.mount",Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,json)).Message);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Bind(root,(tip,"other.part"));
            StringAssert.Contains("unit.coupler",Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,json)).Message);
            recipe["links"][0]["moving"]["id"]=Id(arm);
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,recipe.ToString()));
        }

        [Test]
        public void RematesDifferentDriveAndReplaysAfterPrefabReloadAndReplacement()
        {
            var recipe=Recipe();
            string path=AssetDatabase.GenerateUniqueAssetPath("Assets/SceneReplaySocketTest.prefab");
            var target=new GameObject("Second machine");
            try
            {
                var mount=Add("Station",Vector3.up,target.transform);
                var coupler=Add("Coupling",Vector3.left,target.transform);
                Transform Drive(PrimitiveType type,float length)
                {
                    var body=GameObject.CreatePrimitive(type).transform;
                    body.SetParent(target.transform,false);
                    body.localPosition=Vector3.back;
                    var input=Add("P",Vector3.forward*.5f,body);
                    var output=Add("Q",Vector3.back*length,body);
                    Bind(target,(body,"drive.body"),(input,"drive.plug"),(output,"drive.output"),
                        (mount,"unit.mount"),(coupler,"unit.coupler"));
                    return body;
                }
                void Connect(Transform body)
                {
                    var result=UnityModelAgent.Run(target,recipe.ToString());
                    Assert.AreEqual(2,UnityEditPreview.Apply(target,(string)result["ticket"]));
                    Assert.Less(Vector3.Distance(body.GetChild(0).position,mount.position+mount.forward*.2f),1e-5);
                    Assert.Less(Vector3.Distance(body.GetChild(1).position,coupler.position),1e-5);
                    Assert.Less(Vector3.Dot(body.GetChild(1).forward,coupler.forward),-.9999f);
                }
                Connect(Drive(PrimitiveType.Cube,.5f));
                Assert.IsNotNull(PrefabUtility.SaveAsPrefabAsset(target,path));
                Object.DestroyImmediate(target);
                // Use an independent instance so a part can be replaced without editing the Prefab.
                target=Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                mount=target.transform.GetChild(0);
                coupler=target.transform.GetChild(1);
                var old=target.transform.GetChild(2);
                Assert.Less(Vector3.Distance(old.GetChild(1).position,coupler.position),1e-5);
                coupler.position+=Vector3.right;
                Connect(old);
                Object.DestroyImmediate(old.gameObject);
                var next=Drive(PrimitiveType.Cylinder,1.25f);
                var stamp=UnitySelectionStamp.Capture(target);
                Connect(next);
                Undo.PerformUndo();
                Assert.AreEqual(stamp,UnitySelectionStamp.Capture(target));
            }
            finally
            {
                if (target!=null) Object.DestroyImmediate(target);
                AssetDatabase.DeleteAsset(path);
            }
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
