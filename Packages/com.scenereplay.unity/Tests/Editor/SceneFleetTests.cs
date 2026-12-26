using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using UnityEditor;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class SceneFleetTests
    {
        private GameObject root;
        private Transform a,b,c;
        [SetUp]
        public void Begin()
        {
            root=new GameObject("Warehouse");
            Transform Box(string name,float scale)
            {
                var t=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
                t.SetParent(root.transform,false);
                t.name=name;
                t.localScale=Vector3.one*scale;
                return t;
            }
            a=Box("Case1",1);
            b=Box("Case2",2);
            c=Box("Bin",1);
        }
        [TearDown] public void End()=>Object.DestroyImmediate(root);

        [Test]
        public void PagesBoundedSelectionAndRejectsChangedRevision()
        {
            for (int i=0;i<5000;i++) new GameObject("Shelf").transform.SetParent(root.transform,false);
            var query=JObject.Parse("{'action':'inventory','name':'shelf','limit':12}");
            var first=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(5000,(int)first["matched"]);
            Assert.AreEqual(12,((JArray)first["rows"]).Count);
            query["revision"]=first["revision"];
            query["offset"]=first["next"];
            var second=UnitySceneFleet.Run(root,query);
            Assert.AreNotEqual((string)first["rows"][0]["id"],(string)second["rows"][0]["id"]);
            root.transform.GetChild(4).name="Renamed";
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,query));
        }

        private JObject Layout()
        {
            var ids=new JArray();
            foreach (var part in new[]{a,b,c}) ids.Add("unity:"+part.GetInstanceID());
            return new JObject { ["action"]="layout",["axis"]="x",["gap"]=0.25,["ids"]=ids };
        }

        [Test]
        public void InvalidBookmarkCannotTurnNameHintsIntoAnEdit()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,
                "{'mode':'scene','action':'bookmark','nodeId':''}"));
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,
                "{'mode':'scene','action':'resolve','bookmark':{'version':2,'name':'Case1'}}"));
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void UsesWorldBoundsOfUnequalAssetsWithSingleUndo()
        {
            var plan=UnitySceneFleet.Run(root,Layout());
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(2,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(1.75f,b.position.x,1e-5f);
            Assert.AreEqual(3.5f,c.position.x,1e-5f);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,c.position);
            Assert.AreEqual(Vector3.zero,b.position);
        }

        [Test]
        public void RejectsInactiveSkinReferencingASiblingBone()
        {
            var go=new GameObject("Outfit");
            go.transform.SetParent(root.transform);
            go.SetActive(false);
            go.AddComponent<SkinnedMeshRenderer>().bones=new[]{b};
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,Layout()));
        }

        [Test]
        public void RefusesPartialWriteWhenLastTargetWasEdited()
        {
            var ticket=UnitySceneFleet.Run(root,Layout())["ticket"];
            c.localScale*=2;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)ticket));
            Assert.AreEqual(Vector3.zero,b.position);
            var invalid=Layout();
            invalid["ids"][1]=invalid["ids"][0];
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,invalid));
        }
    }
}
