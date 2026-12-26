using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class TubeRecoveryTests
    {
        private Mesh mesh;
        private GameObject root,copy;
        private Object previous;

        [SetUp]
        public void Setup()
        {
            previous=Selection.activeObject;
            root=new GameObject("Curved handle",typeof(MeshFilter),typeof(MeshRenderer));
            root.GetComponent<MeshFilter>().sharedMesh=mesh=new Mesh();
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject=previous;
            if (copy!=null && copy!=root) Object.DestroyImmediate(copy);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private void Build(bool closed,bool dent=false,int n=12,bool oval=false,bool asymmetric=false)
        {
            const int count=13;
            var positions=new List<Vector3>();
            var triangles=new List<int>();
            for (int j=0;j<count;j++)
            {
                float a=Mathf.PI*j/(count-1);
                var radial=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
                for (int k=0;k<n;k++)
                {
                    float t=k*2*Mathf.PI/n;
                    float scale=j==0 || j==count-1?0.45f:1;
                    var p=radial+0.1f*(scale*Mathf.Cos(t)*radial+Mathf.Sin(t)*Vector3.up);
                    if (oval)
                    {
                        var tilted=0.5f*radial+0.25f*Vector3.Cross(radial,Vector3.up);
                        p=radial+0.1f*(Mathf.Cos(t)*tilted+Mathf.Sin(t)*Vector3.up);
                        if (asymmetric && j==5 && k==n/4) p+=0.007f*Vector3.up;
                    }
                    if (dent && j==5 && k==0) p=radial-0.02f*radial;
                    positions.Add(p);
                    int x=j*n+k, y=j*n+(k+1)%n;
                    if (j<count-1) triangles.AddRange(new[]{x,y,x+n,y,y+n,x+n});
                    if (closed && j==0) triangles.AddRange(new[]{count*n,y,x});
                    if (closed && j==count-1) triangles.AddRange(new[]{count*n+1,x,y});
                }
            }
            if (closed) positions.AddRange(new[]{Vector3.right,Vector3.left});
            mesh.SetVertices(positions);
            mesh.SetTriangles(triangles,0);
            mesh.colors=positions.Select(p=>Color.Lerp(Color.red,Color.white,p.z)).ToArray();
            mesh.uv=positions.Select(p=>new Vector2(p.x,p.z)).ToArray();
            mesh.RecalculateNormals();
        }

        [Test]
        public void RemovedSurfaceInvalidatesPendingGeometryEdit()
        {
            Build(false);
            UnityHybridRecovery.Create(root);
            copy=Selection.activeGameObject;
            var filter=copy.GetComponentInChildren<MeshFilter>();
            var old=filter.sharedMesh;
            var preview=JObject.Parse(UnityGeometryEdit.Run(copy,"{'edits':[{'nodeId':'m0.r0','coordinates':{'/path/6/y':0.01}}]}"));
            Object.DestroyImmediate(filter.GetComponent<UnitySurfaceBinding>());
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(copy,(string)preview["ticket"]));
            Assert.AreSame(old,filter.sharedMesh);
        }

        [Test]
        public void SweepReferenceAxisChangeCannotTwistSourceSeams()
        {
            Build(false);
            UnityHybridRecovery.Create(root);
            copy=Selection.activeGameObject;
            var filter=copy.GetComponentInChildren<MeshFilter>();
            var old=filter.sharedMesh;
            var error=Assert.Throws<InvalidOperationException>(()=>UnityGeometryEdit.Run(copy,
                "{'edits':[{'nodeId':'m0.r0','coordinates':{'/path/0/y':0.95}}]}"));
            StringAssert.Contains("shape.surface.frame",error.Message);
            Assert.AreSame(old,filter.sharedMesh);
        }

        [Test]
        public void TubeGoalScalesTheSectionButKeepsTheSpine()
        {
            Build(false);
            var blocked=UnityModelAgent.Run(root,"{'mode':'edit','goal':{'kind':'tubeRadius','factor':1.12}}");
            Assert.IsFalse((bool)blocked["accepted"]);
            Assert.IsNotEmpty((JArray)blocked["attempts"][0]["regressions"]);
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
            var result=UnityModelAgent.Run(root,"{'mode':'edit','goal':{'kind':'tubeRadius','factor':0.88}}");
            copy=Selection.activeGameObject;
            Assert.IsTrue((bool)result["accepted"],result.ToString());
            Assert.AreEqual("sweepSamples",(string)result["analysis"]["parts"][0]["binding"]);
            Assert.AreEqual(13,(int)result["after"]["parts"][0]["pathPoints"]);
            Assert.AreEqual(0.176f,copy.GetComponentInChildren<MeshFilter>().sharedMesh.bounds.size.y,0.0002f);
            Assert.AreEqual(0.20f,mesh.bounds.size.y,0.0002f);
            Undo.PerformUndo();
            Assert.IsTrue(copy==null);
        }

        [TestCase(false,12,false)]
        [TestCase(true,12,false)]
        [TestCase(true,8,false)]
        [TestCase(false,24,true)]
        public void TubeRetainsVariableEndsDuringProfileAndSpineEdits(bool closed,int segments,bool oval)
        {
            Build(closed,n:segments,oval:oval);
            var report=UnityHybridRecovery.Create(root);
            copy=Selection.activeGameObject;
            Assert.IsTrue((bool?)report["parts"][0]["measuredSweep"]==true,report.ToString());
            var filter=copy.GetComponentInChildren<MeshFilter>();
            var old=filter.sharedMesh;
            var model=JObject.Parse(UnityGeometryEdit.Run(copy,"{'nodeId':'m0.r0'}"))["geometry"];
            var profile=model["profile"];
            foreach (var point in profile)
            {
                point["x"]=(float)point["x"]*1.12f;
                point["y"]=(float)point["y"]*1.12f;
            }
            var edits=new JObject { ["edits"]=new JArray(new JObject { ["nodeId"]="m0.r0",["profile"]=profile }) };
            var plan=JObject.Parse(UnityGeometryEdit.Run(copy,edits.ToString()));
            Assert.AreSame(old,filter.sharedMesh);
            UnityEditPreview.Apply(copy,(string)plan["ticket"]);
            var changed=filter.sharedMesh;
            CollectionAssert.AreEqual(old.uv,changed.uv);
            CollectionAssert.AreEqual(old.colors,changed.colors);
            CollectionAssert.AreEqual(old.triangles,changed.triangles);
            Assert.AreEqual(0.224f,changed.bounds.size.y,0.0002f);
            for (int i=0;i<3;i++)
                Assert.AreEqual(changed.bounds.size[i],(float)plan["changes"][0]["localSize"][i],0.00001f);
            Undo.PerformUndo();
            Assert.AreSame(old,filter.sharedMesh);

            string move="{'edits':[{'nodeId':'m0.r0','coordinates':{'/path/6/y':0.025}}]}";
            UnityEditPreview.Apply(copy,(string)JObject.Parse(UnityGeometryEdit.Run(copy,move))["ticket"]);
            var center=filter.sharedMesh.vertices.Where(p=>Mathf.Abs(p.x)<(oval?0.04f:0.01f)).ToArray();
            Assert.AreEqual(segments,center.Length);
            Assert.AreEqual(0.025f,center.Average(p=>p.y),1e-5f);
            Undo.PerformUndo();
            Assert.AreSame(old,filter.sharedMesh);
        }

        [Test]
        public void LocalBulgeIsNotAUniformOval()
        {
            Build(false,n:24,oval:true,asymmetric:true);
            var report=UnityHybridRecovery.Create(root);
            copy=Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"],report.ToString());
            CollectionAssert.AreEqual(mesh.triangles,copy.GetComponentInChildren<MeshFilter>().sharedMesh.triangles);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void IncompleteOrFoldedTubeCannotBeRebuilt(bool dent)
        {
            Build(false,dent);
            if (!dent) mesh.triangles=mesh.triangles.Skip(3).ToArray();
            var report=UnityHybridRecovery.Create(root);
            copy=Selection.activeGameObject;
            Assert.AreEqual(0,(int)report["parametric"],report.ToString());
            CollectionAssert.AreEqual(mesh.triangles,copy.GetComponentInChildren<MeshFilter>().sharedMesh.triangles);
        }
    }
}
