using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class SpanRecoveryTests
    {
        private GameObject root;
        private MeshFilter filter;
        private Mesh mesh;

        [SetUp]
        public void Setup()
        {
            root=new GameObject("beam",typeof(MeshRenderer),typeof(MeshFilter));
            filter=root.GetComponent<MeshFilter>();
            // A diagonal UV seam, two turned end tabs and one unused residual vertex.
            mesh=new Mesh();
            mesh.vertices=new[] { Vector3.zero,new Vector3(8,0,0),new Vector3(8,1,0),Vector3.up,
                Vector3.zero,new Vector3(8,1,0),new Vector3(-1,.5f,.5f),new Vector3(9,.5f,.5f),
                new Vector3(100,0,0) };
            mesh.subMeshCount=2;
            mesh.SetTriangles(new[] { 0,1,2,4,5,3 },0);
            mesh.SetTriangles(new[] { 0,3,6,2,1,7 },1);
            mesh.uv=Enumerable.Range(0,9).Select(i=>new Vector2(i/9f,1)).ToArray();
            mesh.uv3=mesh.uv.Reverse().ToArray();
            mesh.colors32=Enumerable.Range(0,9).Select(i=>new Color32(20,(byte)i,180,255)).ToArray();
            mesh.RecalculateNormals();
            mesh.tangents=Enumerable.Repeat(new Vector4(1,0,0,1),9).ToArray();
            filter.sharedMesh=mesh;
        }

        [TearDown]
        public void Release()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private JObject Run(string json)=>UnitySpanRecovery.Run(root,JObject.Parse(json));

        [Test]
        public void ASeparateModuleNeedsExplicitAxisAndCannotStretchIntegralFittings()
        {
            Assert.IsFalse((bool)Run("{'full':true,'axis':'x'}")["available"]);
            mesh.SetTriangles(new int[0],1);
            var positions=mesh.vertices;
            positions[1].y+=1e-7f;
            mesh.vertices=positions;
            Assert.IsFalse((bool)Run("{}")["available"]);
            Assert.Throws<ArgumentException>(()=>Run("{'full':true}"));
            Assert.Throws<ArgumentException>(()=>Run("{'full':true,'axis':'x','factor':1.2}"));
            var request=Run("{'full':true,'axis':'x','anchor':'low','factor':1.2}");
            UnityEditPreview.Apply(root,(string)request["ticket"]);
            var actual=filter.sharedMesh.vertices;
            Assert.AreEqual(9.6f,actual[1].x,1e-5f);
            Assert.AreEqual(Vector3.zero,actual[0]);
            Assert.AreEqual(mesh.vertices[6],actual[6]);
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void OnlyRigidCapsCanRetainPreexistingZeroAreaFaces()
        {
            mesh.SetTriangles(new[]{1,1,2},1);
            Assert.Throws<ArgumentException>(()=>Run("{}"));
            var plan=Run("{'full':true,'axis':'x','anchor':'low','factor':1.2}");
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            CollectionAssert.AreEqual(new[]{1,1,2},filter.sharedMesh.GetTriangles(1));
            Undo.PerformUndo();
            mesh.SetTriangles(new[]{0,1,1},1);
            Assert.IsFalse((bool)Run("{'full':true,'axis':'x'}")["available"]);
        }

        [TestCase(0,1.25f)]
        [TestCase(1,.5f)]
        [TestCase(2,2f)]
        public void RecoversAllAxesAndChangesOnlyTheStraightRun(int axis,float factor)
        {
            var original=mesh.vertices;
            for (int i=0;i<original.Length;i++)
            {
                var v=original[i];
                float x=v.x;
                v.x=v[axis];
                v[axis]=x;
                original[i]=v;
            }
            mesh.vertices=original;
            var collider=root.AddComponent<MeshCollider>();
            collider.sharedMesh=mesh;
            root.transform.rotation=Quaternion.Euler(15,30,45);
            var inspect=Run("{}");
            Assert.IsTrue((bool)inspect["available"]);
            var best=inspect["candidates"][0];
            Assert.AreEqual("xyz"[axis].ToString(),(string)best["axis"]);
            Assert.AreEqual(2,(int)best["rails"]);
            Assert.AreEqual(2,(int)best["crossingFaces"]);
            Assert.AreEqual(2,(int)best["rigidFaces"]);
            Assert.IsTrue((bool)best["lowFeature"] && (bool)best["highFeature"]);
            var report=UnitySpanRecovery.Run(root,new JObject { ["action"]="preview",["axis"]="auto",["factor"]=factor });
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreEqual(8,(int)report["span"]["movedVertices"]);
            Assert.AreEqual(8*factor,(float)report["span"]["measuredLength"],1e-6);
            float shift=(factor-1)*4;
            Assert.AreEqual(shift,(float)report["span"]["deltaPerEnd"],1e-6);
            UnityEditPreview.Apply(root,(string)report["ticket"]);
            var copy=filter.sharedMesh;
            Assert.AreNotSame(mesh,copy);
            Assert.AreSame(copy,collider.sharedMesh);
            var points=copy.vertices;
            for (int i=0;i<8;i++)
            {
                var expected=original[i];
                expected[axis]+=expected[axis]<=0 ? -shift : shift;
                Assert.AreEqual(expected,points[i]);
            }
            Assert.AreEqual(points[0],points[4]);
            Assert.AreEqual(points[2],points[5]);
            Assert.AreEqual(original[8],points[8]);
            Assert.AreEqual(2+8*factor,copy.bounds.size[axis],1e-6);
            Assert.AreEqual(original[6]-original[0],points[6]-points[0]);
            Assert.AreEqual(original[7]-original[1],points[7]-points[1]);
            CollectionAssert.AreEqual(original,mesh.vertices);
            CollectionAssert.AreEqual(mesh.uv,copy.uv);
            CollectionAssert.AreEqual(mesh.uv3,copy.uv3);
            CollectionAssert.AreEqual(mesh.colors32,copy.colors32);
            CollectionAssert.AreEqual(mesh.normals,copy.normals);
            CollectionAssert.AreEqual(mesh.tangents,copy.tangents);
            for (int i=0;i<2;i++) CollectionAssert.AreEqual(mesh.GetTriangles(i),copy.GetTriangles(i));
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
            Assert.AreSame(mesh,collider.sharedMesh);
        }

        [TestCase("low",1.2f)]
        [TestCase("high",.8f)]
        public void AnchorFixesOneSideAndTranslatesTheOtherIncludingTabAndSeam(string anchor,float factor)
        {
            var p=mesh.vertices;
            var plan=UnitySpanRecovery.Run(root,new JObject { ["anchor"]=anchor, ["axis"]="x",
                ["interval"]=new JArray(0,8), ["factor"]=factor });
            var span=plan["span"];
            Assert.AreEqual(4,(int)span["movedVertices"]);
            Assert.AreEqual(8*factor,(float)span["measuredLength"],1e-5f);
            Assert.AreEqual(anchor=="low"?0:8*(1-factor),(float)span["lowDelta"],1e-5f);
            Assert.AreEqual(anchor=="high"?0:8*(factor-1),(float)span["highDelta"],1e-5f);
            Assert.IsNull(span["deltaPerEnd"]);
            Assert.AreSame(mesh,filter.sharedMesh);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var after=filter.sharedMesh.vertices;
            for (int i=0;i<p.Length;i++)
            {
                var expected=p[i];
                if (i!=8 && (p[i].x<=0)!=(anchor=="low"))
                    expected.x+=8*(anchor=="low"?factor-1:1-factor);
                Assert.AreEqual(expected,after[i]);
            }
            Undo.PerformUndo();
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        private GameObject Box(float x)
        {
            var box=GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.transform.SetParent(root.transform,false);
            box.transform.localPosition=new Vector3(x,.5f,.5f);
            return box;
        }

        private JObject Anchored(GameObject follower=null)
        {
            var request=new JObject { ["mode"]="span", ["axis"]="x", ["anchor"]="low", ["factor"]=1.2,
                ["focus"]="unity:"+root.transform.GetInstanceID() };
            if (follower!=null) request["follow"]="unity:"+follower.transform.GetInstanceID();
            return UnityModelAgent.Run(root,request.ToString());
        }

        [Test]
        public void MotorFollowsContactInWorldSpaceWithOneUndoAndNoSourceWrites()
        {
            var left=Box(-1.5f);
            var motor=Box(9.5f);
            var material=motor.GetComponent<MeshRenderer>().sharedMaterial;
            root.GetComponent<MeshRenderer>().sharedMaterials=new[] { material,material };
            var collider=root.AddComponent<MeshCollider>();
            collider.sharedMesh=mesh;
            root.transform.localScale=new Vector3(2,1,1);
            root.transform.rotation=Quaternion.Euler(0,30,0);
            var start=UnitySelectionStamp.Capture(root);
            var motorMesh=motor.GetComponent<MeshFilter>().sharedMesh;
            var plan=Anchored(motor);
            Assert.AreEqual(start,UnitySelectionStamp.Capture(root));
            Assert.AreEqual(2,(int)plan["span"]["contacts"]);
            Assert.AreEqual(2,(int)plan["affectedTransforms"]);
            Assert.AreEqual(2,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(11.1f,motor.transform.localPosition.x,1e-5f);
            Assert.AreEqual(-1.5f,left.transform.localPosition.x);
            Assert.AreSame(motorMesh,motor.GetComponent<MeshFilter>().sharedMesh);
            Assert.AreSame(filter.sharedMesh,collider.sharedMesh);
            CollectionAssert.AreEqual(new[] { material,material },root.GetComponent<MeshRenderer>().sharedMaterials);
            var join=root.transform.TransformPoint(filter.sharedMesh.vertices[7]);
            Assert.Less(Vector3.Distance(join,motor.transform.TransformPoint(Vector3.left*.5f)),1e-5f);
            Assert.AreEqual(2,(int)JObject.Parse(UnityMeshContacts.Scan(root))["total"]);
            Undo.PerformUndo();
            Assert.AreEqual(start,UnitySelectionStamp.Capture(root));
            Assert.AreSame(mesh,collider.sharedMesh);
        }

        [Test]
        public void RefusesBrokenContactUnattachedFollowersAndObstructedDestination()
        {
            var motor=Box(9.5f);
            var obstacle=Box(11.5f);
            var stamp=UnitySelectionStamp.Capture(root);
            foreach (var follower in new[] { null,obstacle,motor })
                Assert.Throws<ArgumentException>(()=>Anchored(follower));
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            Object.DestroyImmediate(obstacle);
            var plan=Anchored(motor);
            motor.transform.localPosition+=Vector3.up;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [Test]
        public void CannotSwitchPadsOnTheSameRendererEvenWhenContactCountsMatch()
        {
            var fixture=new GameObject("Two pads",typeof(MeshFilter),typeof(MeshRenderer));
            fixture.transform.SetParent(root.transform,false);
            var points=new[] { new Vector3(9,.4f,.4f),new Vector3(9,.6f,.4f),new Vector3(9,.5f,.6f) };
            var pads=new Mesh { vertices=points.Concat(points.Select(p=>p+1.6f*Vector3.right)).ToArray(),
                triangles=new[] { 0,1,2,3,4,5 } };
            try
            {
                fixture.GetComponent<MeshFilter>().sharedMesh=pads;
                var pair=JObject.Parse(UnityMeshContacts.Scan(root))["pairs"].Single();
                Assert.AreEqual(1,(int)pair["contactPairs"]);
                var before=UnitySelectionStamp.Capture(root);
                StringAssert.Contains("shape.span.contacts",Assert.Throws<ArgumentException>(()=>Anchored()).Message);
                Assert.AreEqual(before,UnitySelectionStamp.Capture(root));
            }
            finally { Object.DestroyImmediate(pads); }
        }

        [Test]
        public void MultipleIntervalsRequireExplicitSelectionWhenAnchored()
        {
            var p=mesh.vertices.Take(8).ToArray();
            var ids=mesh.triangles;
            mesh.Clear(false);
            mesh.vertices=p.Concat(p.Select(v=>v+Vector3.right*12)).ToArray();
            mesh.triangles=ids.Concat(ids.Select(i=>i+8)).ToArray();
            Assert.AreEqual(2,Run("{'axis':'x'}")["candidates"].Count());
            Assert.Throws<ArgumentException>(()=>Run("{'axis':'x','anchor':'low','factor':1.2}"));
            var plan=Run("{'axis':'x','anchor':'low','factor':1.2,'interval':[12,20]}");
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            CollectionAssert.AreEqual(p,filter.sharedMesh.vertices.Take(8));
            Undo.PerformUndo();
        }

        [TestCase(0,true)]
        [TestCase(4,false)]
        public void SeparateCollarMustTouchTheRailEndpointsInsideItsFace(int offset,bool expected)
        {
            // Rebuild as a positions-only fixture. Keeping the old layout would leave
            // normals and tangents uninitialized after changing the vertex count.
            mesh.Clear(false);
            mesh.vertices=new[] { Vector3.zero,new Vector3(8,0,0),new Vector3(8,1,0),Vector3.up,
                new Vector3(0,offset-1,-1),new Vector3(0,offset+2,-1),new Vector3(0,offset-1,1),
                new Vector3(0,offset+2,1),new Vector3(-1,offset+2,1),new Vector3(-1,offset-1,1) };
            mesh.triangles=new[] { 0,1,2,0,2,3, 4,5,6,5,7,6,6,7,8,6,8,9 };
            Assert.IsEmpty(mesh.normals);
            Assert.IsEmpty(mesh.tangents);
            Assert.AreEqual(expected,(bool)Run("{'axis':'x'}")["available"]);
            if (!expected) return;
            var plan=Run("{'axis':'x','factor':1.25}");
            Assert.IsTrue((bool)plan["span"]["lowFeature"]);
            Assert.IsFalse((bool)plan["span"]["highFeature"]);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            var result=filter.sharedMesh.vertices;
            Assert.AreEqual(-1,result[4].x);
            Assert.AreEqual(-2,result[8].x);
            Assert.AreEqual(9,result[1].x);
            Undo.PerformUndo();
        }

        [Test]
        public void APlainSubdividedStripIsNotAnEndFeature()
        {
            mesh.Clear(false);
            mesh.vertices=new[] { Vector3.zero,new Vector3(8,0,0),new Vector3(8,1,0),Vector3.up,
                new Vector3(-1,0,0),new Vector3(-1,1,0) };
            mesh.triangles=new[] { 0,1,2,0,2,3,4,0,3,4,3,5 };
            Assert.IsFalse((bool)Run("{'axis':'x'}")["available"]);
            Assert.Throws<ArgumentException>(()=>Run("{'axis':'x','factor':1.2}"));
            mesh.triangles=new[] { 0,1,2,0,2,3 };
            Assert.IsFalse((bool)Run("{}")["available"]);
        }

        [Test]
        public void TaperWithOnlyOneRailAndUnrelatedCrossingFacesAreRejected()
        {
            var p=mesh.vertices;
            p[2]=p[5]=new Vector3(8,1.2f,0);
            mesh.vertices=p;
            Assert.IsFalse((bool)Run("{'axis':'x'}")["available"]);
            p[2]=p[5]=new Vector3(8,1,0);
            mesh.vertices=p;
            mesh.SetTriangles(new[] { 0,3,6,2,1,7, 6,1,2 },1);
            Assert.IsFalse((bool)Run("{'axis':'x'}")["available"]);
            mesh.SetTriangles(new[] { 0,3,6,2,1,7, 0,4,1 },1);
            Assert.Throws<ArgumentException>(()=>Run("{'axis':'x','factor':1.2}"));
        }

        [Test]
        public void InspectionPreservesATicketButStaleAttributesOrFailedPreviewBlockIt()
        {
            var plan=Run("{'axis':'x','factor':1.25,'maxDisplacement':1}");
            Run("{'action':'inspect'}");
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Undo.PerformUndo();
            plan=Run("{'factor':1.25}");
            mesh.uv3=new Vector2[9];
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            plan=Run("{'factor':1.25}");
            Assert.Throws<ArgumentException>(()=>Run("{'factor':1.25,'maxDisplacement':0.9}"));
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreSame(mesh,filter.sharedMesh);
        }

        [TestCase("{'axis':'t','factor':1.2}")]
        [TestCase("{'anchor':'low','factor':1.25,'maxDisplacement':1.9}")]
        [TestCase("{'anchor':'bad','factor':1.2}")]
        [TestCase("{'anchor':'high','factor':1.2,'interval':[0,7]}")]
        [TestCase("{'factor':1.2,'interval':[0]}")]
        [TestCase("{'anchor':'low','action':'inspect'}")]
        [TestCase("{'follow':'unity:0','factor':1.1}")]
        [TestCase("{'factor':1}")]
        [TestCase("{'factor':0.49}")]
        [TestCase("{'factor':2.1}")]
        [TestCase("{'factor':1.1,'maxDisplacement':-1}")]
        [TestCase("{'action':'preview'}")]
        [TestCase("{'action':'inspect','factor':1.1}")]
        [TestCase("{'action':'apply','factor':1.1}")]
        [TestCase("{'factor':1.1,'guess':true}")]
        public void RejectsInvalidEdits(string request)
        {
            Assert.Throws<ArgumentException>(()=>Run(request));
            Assert.AreSame(mesh,filter.sharedMesh);
        }
    }
}
