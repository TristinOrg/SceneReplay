using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class MeshRegionTests
    {
        private GameObject root;
        private Mesh mesh;
        private Object previous;

        [SetUp]
        public void Setup()
        {
            previous = Selection.activeObject;
            root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var filter = root.GetComponent<MeshFilter>();
            mesh = new Mesh();
            mesh.CombineMeshes(new[] { Vector3.zero, Vector3.one }.Select(p => new CombineInstance
                { mesh = filter.sharedMesh, transform = Matrix4x4.Translate(p) }).ToArray(), false);
            filter.sharedMesh = mesh;
        }

        [TearDown]
        public void Cleanup()
        {
            Selection.activeObject = previous;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private void Chair()
        {
            var source = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var cube = source.GetComponent<MeshFilter>().sharedMesh;
            CombineInstance Box(float x, float y, float z, float w, float h, float d) => new()
            {
                mesh = cube, transform = Matrix4x4.TRS(new Vector3(x,y,z), Quaternion.identity, new Vector3(w,h,d))
            };
            mesh.Clear();
            mesh.CombineMeshes(new[] { Box(0,1,0,2,0.2f,2), Box(0,1.7f,0.9f,2,1.2f,0.2f),
                Box(-0.8f,0.45f,-0.8f,0.15f,0.9f,0.15f), Box(0.8f,0.45f,-0.8f,0.15f,0.9f,0.15f),
                Box(-0.8f,0.45f,0.8f,0.15f,0.9f,0.15f), Box(0.8f,0.45f,0.8f,0.15f,0.9f,0.15f) });
            Object.DestroyImmediate(source);
        }

        [TestCase(PrimitiveType.Cylinder, "lowpoly/cylinder")]
        [TestCase(PrimitiveType.Sphere, "lowpoly/sphere")]
        public void CurvedSolidFitCompilesWithOriginalSize(PrimitiveType type, string expected)
        {
            var source = GameObject.CreatePrimitive(type);
            GameObject created = null;
            try
            {
                var report = UnityPrimitiveFit.Run(source, report: true);
                Assert.AreEqual(0, (int)report["rejected"], report.ToString());
                Assert.AreEqual(expected, (string)report["parts"][0]["type"]);
                created = UnitySceneAssets.Create(UnityPrimitiveFit.Run(source).ToString());
                Assert.Less((created.GetComponentInChildren<Renderer>().bounds.size -
                    source.GetComponent<Renderer>().bounds.size).magnitude, 0.02f);
            }
            finally
            {
                Object.DestroyImmediate(source);
                if (created != null) Object.DestroyImmediate(created);
            }
        }

        [TestCase("union",1.5f)]
        [TestCase("intersection",0.5f)]
        [TestCase("difference",0.5f)]
        public void SolidOperationsMatchOverlappingCubeVolumes(string operation,float expected)
        {
            var points = mesh.vertices;
            for (int i = points.Length/2; i < points.Length; i++) points[i] += new Vector3(-0.5f,-1,-1);
            mesh.vertices = points;
            var request = new JObject { ["operation"] = operation, ["a"] = "r0", ["b"] = "r1", ["resolution"] = 12 };
            var report = UnitySolidBoolean.Run(root,request.ToString());
            Assert.AreEqual(expected,(float)report["volume"],0.0001f);
            Assert.IsTrue((bool)UnityMeshTopology.Inspect(Selection.activeGameObject)["closed"]);
            Undo.PerformUndo();
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
        }

        [TestCase("cut",22)]
        [TestCase("extrude",20)]
        [TestCase("bevel",20)]
        [TestCase("subdivide",16)]
        public void LocalOperationsKeepCubeClosed(string operation,int triangles)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                var request = new JObject { ["operation"] = operation, ["axis"] = "y", ["at"] = 0,
                    ["surface"] = "s0", ["distance"] = 0.1f };
                var result = UnitySurfaceTools.Run(cube,request.ToString());
                var topology = UnityMeshTopology.Inspect(Selection.activeGameObject);
                Undo.PerformUndo();
                Assert.AreEqual(triangles,(int)result["triangles"]);
                Assert.IsTrue((bool)topology["closed"],topology.ToString());
            }
            finally { Object.DestroyImmediate(cube); }
        }

        [TestCase("union",1.317f)]
        [TestCase("difference",0.317f)]
        [TestCase("intersection",0.683f)]
        public void PrecisionClippingSealsNonGridFaces(string op,float volume)
        {
            var points = mesh.vertices;
            for (int i=points.Length/2;i<points.Length;i++) points[i] -= new Vector3(0.683f,1,1);
            mesh.vertices = points;
            var request = new JObject { ["operation"]=op, ["a"]="r0", ["b"]="r1", ["mode"]="precision" };
            var result = UnitySolidBoolean.Run(root,request.ToString());
            try
            {
                Assert.AreEqual(volume,(float)result["volume"],0.00001f);
                Assert.IsTrue((bool)UnityMeshTopology.Inspect(Selection.activeGameObject)["closed"]);
            }
            finally { Undo.PerformUndo(); }
        }

        [TestCase(1f,1,2)]
        [TestCase(-1f,1,1)]
        [TestCase(-1f,2,2)]
        public void SegmentationSeparatesValleysAndMaterialsButKeepsConvexEdges(float height,int slots,int expected)
        {
            mesh.Clear();
            mesh.vertices = new[] {Vector3.zero,Vector3.right,Vector3.up,new Vector3(0,-1,height)};
            mesh.subMeshCount = slots;
            if (slots == 1) mesh.triangles = new[] {0,1,2,1,0,3};
            else { mesh.SetTriangles(new[] {0,1,2},0); mesh.SetTriangles(new[] {1,0,3},1); }
            Assert.AreEqual(1,(int)UnityMeshRegions.Inspect(root)["total"]);
            Assert.AreEqual(expected,(int)UnityMeshRegions.Inspect(root,segments:true)["total"]);
        }

        [TestCase("把椅子加宽20%，保持腿部比例")]
        [TestCase("chair wider 20%")]
        public void SemanticChairResizesPanelsAndRepositionsLegs(string instruction)
        {
            Chair();
            var report = UnitySemanticModeling.Run(root,instruction);
            var copy = Selection.activeGameObject;
            try
            {
                Assert.IsTrue((bool)report["accepted"],report.ToString());
                Assert.AreEqual(4,(int)report["steps"][0]["moves"]);
                Assert.AreEqual(2,report["steps"][0]["scaled"].Count());
                var renderers = copy.GetComponentsInChildren<MeshRenderer>();
                Assert.AreEqual(2,renderers.Count(r=>Mathf.Abs(r.bounds.size.x-2.4f)<0.001f));
                Assert.AreEqual(4,renderers.Count(r=>Mathf.Abs(r.bounds.size.x-0.15f)<0.001f &&
                    Mathf.Abs(r.bounds.center.x)>0.95f));
                Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
                Undo.PerformUndo();
                Assert.IsTrue(copy==null);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [TestCase("把这张椅子加宽20%，保持腿部比例，再把靠背高度设为132厘米")]
        [TestCase("make the chair 20% wider and then set the backrest height to 132cm")]
        [TestCase("chair wider by 20% then backrest taller 120mm")]
        public void BilingualCompositionExecutesInOrderWithOneUndo(string text)
        {
            Chair();
            int before=root.scene.rootCount;
            var plan=UnitySemanticModeling.Plan(root,text);
            Assert.AreEqual(2,plan["steps"].Count());
            Assert.AreEqual(before,root.scene.rootCount);
            var result=UnitySemanticModeling.Run(root,text);
            var copy=Selection.activeGameObject;
            try
            {
                Assert.IsTrue((bool)result["accepted"],result.ToString());
                Assert.AreEqual(2,(int)result["requestedSteps"]);
                var parts=copy.GetComponentsInChildren<MeshRenderer>().Select(r=>r.bounds).ToArray();
                Assert.AreEqual(1.32f,parts.Max(p=>p.size.y),0.0001f);
                Assert.AreEqual(2.4f,parts.Max(p=>p.size.x),0.0001f);
                Undo.PerformUndo();
                Assert.AreEqual(before,root.scene.rootCount);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [TestCase("把椅子加宽10%，再把墙加高1米")]
        [TestCase("chair wider 10% then unknown operation")]
        [TestCase("chair wider 150%")]
        public void BadCompositionDoesNotLeavePartialHybrid(string text)
        {
            Chair();
            Selection.activeGameObject=root;
            int count=root.scene.rootCount;
            Assert.Throws<ArgumentException>(()=>UnitySemanticModeling.Run(root,text));
            Assert.AreEqual(count,root.scene.rootCount);
            Assert.AreSame(root,Selection.activeGameObject);
        }

        [TestCase("把靠背宽度设为椅面的90%，再把靠背与椅面左对齐")]
        [TestCase("set the backrest width to 90% of the seat then align backrest right with seat")]
        public void SpatialInstructionsUseLiveDimensionsAndKeepTheContact(string text)
        {
            Chair();
            var report=UnitySemanticModeling.Run(root,text);
            var copy=Selection.activeGameObject;
            try
            {
                Assert.IsTrue((bool)report["accepted"],report.ToString());
                var back=copy.GetComponentsInChildren<MeshRenderer>().Select(r=>r.bounds).Single(b=>b.size.y>1);
                Assert.AreEqual(1.8f,back.size.x,0.0001f);
                Assert.AreEqual(text.Contains("right")?0.1f:-0.1f,back.center.x,0.0001f);
                Assert.AreEqual(1.1f,back.min.y,0.0001f);
                Undo.PerformUndo();
                Assert.IsTrue(copy==null);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [TestCase(0.5f,true)]
        [TestCase(1f,false)]
        public void VisualSearchKeepsOnlyBestValidLayoutOrRestoresSelection(float minimum,bool accept)
        {
            Chair();
            Selection.activeGameObject=root;
            int count=root.scene.rootCount;
            var request=new JObject { ["instruction"]="chair wider 15% then backrest taller 10%", ["minSilhouetteIoU"]=minimum };
            var report=UnityPlanSearch.Run(root,request.ToString());
            var copy=Selection.activeGameObject;
            try
            {
                Assert.AreEqual(accept,(bool)report["accepted"],report.ToString());
                Assert.AreEqual(4,report["attempts"].Count());
                Assert.AreEqual(count+(accept?1:0),root.scene.rootCount);
                if (accept)
                {
                    var best=report["attempts"].Where(a=>(bool)a["accepted"]).OrderByDescending(a=>(float)a["score"]).First();
                    Assert.AreEqual((string)best["strategy"],(string)report["selected"]);
                    Assert.IsTrue(JToken.DeepEquals(best["views"],report["silhouetteIoU"]));
                    var boxes=copy.GetComponentsInChildren<MeshRenderer>().Select(r=>r.bounds);
                    Assert.AreEqual(2.3f,boxes.Max(b=>b.size.x),0.0001f);
                    Undo.PerformUndo();
                    Assert.IsTrue(copy==null);
                }
                else Assert.AreSame(root,copy);
                Assert.AreEqual(count,root.scene.rootCount);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [TestCase("再把它加高10%")]
        [TestCase("make it taller 10%")]
        public void FollowUpIsScopedToTheEditedPartAndLatestSuccessfulRequest(string follow)
        {
            Chair();
            var first=UnityModelAgent.Run(root,"{'mode':'edit','instruction':'把靠背加高10%'}");
            var copy=Selection.activeGameObject;
            try
            {
                Assert.IsNotNull(first["context"],first.ToString());
                string json=new JObject { ["mode"]="edit",["context"]=first["context"],["instruction"]=follow }.ToString();
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,json));
                var second=UnityModelAgent.Run(copy,json);
                Assert.AreEqual((string)first["focus"],(string)second["focus"]);
                Assert.AreEqual(1.452f,(float)second["after"]["parts"].Single(p=>(string)p["id"]==(string)first["focus"])["size"][1],0.001f);
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(copy,json));
                Undo.PerformUndo();
                Undo.PerformUndo();
                Assert.IsTrue(copy==null);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [TestCase(2.2f,true)]
        [TestCase(2.4f,false)]
        public void RequestedLengthControlsCommitAndRevertsTheEntireCopy(float length,bool accepted)
        {
            Chair();
            int before=root.scene.rootCount;
            var check=new JObject { ["role"]="furniture.seat",["axis"]="x",["length"]=length };
            var edit=new JObject { ["mode"]="edit",["instruction"]="chair wider 10%",["checks"]=new JArray(check) };
            var result=UnityModelAgent.Run(root,edit.ToString());
            try
            {
                Assert.AreEqual(accepted,(bool)result["accepted"]);
                Assert.AreEqual(accepted,(bool)result["applied"]);
                Assert.AreEqual(2.2f,(float)result["validation"]["results"][0]["actual"],0.001f);
                Assert.AreEqual(before+(accepted?1:0),root.scene.rootCount);
            }
            finally { if ((bool)result["applied"]) Undo.PerformUndo(); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void BatchReportsPerModelFailureAndRestoresSelection(bool commit)
        {
            Chair();
            var bad=GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                Selection.objects=new Object[]{bad,root};
                int count=root.scene.rootCount;
                var request=new JObject { ["mode"]="batch",["commit"]=commit,
                    ["recipe"]=new JObject { ["version"]=1,["instruction"]="backrest taller 10%" } };
                var result=UnityModelAgent.Run(root,request.ToString());
                Assert.AreEqual(1,(int)result["passed"],result.ToString());
                Assert.AreEqual(1,(int)result["failed"]);
                Assert.IsFalse((bool)result["complete"]);
                Assert.AreEqual(commit,(bool)result["applied"]);
                Assert.AreEqual(count+(commit?1:0),root.scene.rootCount);
                CollectionAssert.AreEquivalent(new Object[]{bad,root},Selection.objects);
                if (commit) Undo.PerformUndo();
                Assert.AreEqual(count,root.scene.rootCount);
            }
            finally { Object.DestroyImmediate(bad); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BatchCanRollbackEverySuccessOrUndoAllCommittedModelsInOneStep(bool invalid)
        {
            Chair();
            var other=Object.Instantiate(root);
            var bad=GameObject.CreatePrimitive(PrimitiveType.Cube);
            int before=root.scene.rootCount;
            try
            {
                var request=JObject.Parse("{'mode':'batch','commit':true,'atomic':true,"+
                    "'recipe':{'version':1,'instruction':'backrest taller 10%'}}");
                var roots=invalid?new[]{root,bad,other}:new[]{root,other};
                var result=UnityModelBatch.Run(roots,request);
                Assert.AreEqual(2,(int)result["passed"],result.ToString());
                Assert.AreEqual(!invalid,(bool)result["applied"]);
                Assert.AreEqual(invalid?0:2,(int)result["committed"]);
                Assert.AreEqual(invalid?0:2,result["items"].Count(i=>i["output"]!=null));
                Assert.AreEqual(invalid?before:before+2,root.scene.rootCount);
                if (!invalid) Undo.PerformUndo();
                Assert.AreEqual(before,root.scene.rootCount);
            }
            finally
            {
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(bad);
            }
        }

        [Test]
        public void BatchRejectsOverlappingOrDuplicateSelectionsBeforeEditing()
        {
            var child=new GameObject("Child");
            child.transform.SetParent(root.transform);
            var request=JObject.Parse("{'mode':'batch','recipe':{'version':1,'instruction':'chair wider 10%'}}");
            Assert.Throws<ArgumentException>(()=>UnityModelBatch.Run(new[]{root,child},request));
            Assert.Throws<ArgumentException>(()=>UnityModelBatch.Run(new[]{root,root},request));
        }

        [Test]
        public void PortableRecipeReevaluatesRolesOnASecondChairAndRejectsVersionDrift()
        {
            Chair();
            var first=UnityModelAgent.Run(root,"{'mode':'preview','instruction':'backrest taller 10%','review':true}");
            var recipe=(JObject)first["recipe"];
            Assert.AreEqual(2,recipe.Count);
            Assert.AreEqual(1,(int)recipe["version"]);
            var other=Object.Instantiate(root);
            try
            {
                other.transform.localScale=Vector3.one*2;
                var next=new JObject { ["mode"]="preview",["recipe"]=recipe };
                var result=UnityModelAgent.Run(other,next.ToString());
                var back=result["after"]["parts"].Single(p=>(string)p["role"]=="furniture.back");
                Assert.AreEqual(2.64f,(float)back["size"][1],0.001f);
                next["recipe"]["version"]=2;
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(other,next.ToString()));
                next["recipe"]["version"]=1;
                next["recipe"]["ticket"]="invalid";
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(other,next.ToString()));
            }
            finally { Object.DestroyImmediate(other); }
        }

        [Test]
        public void ProtectedBackrestCannotBeSilentlyScaledWithTheChair()
        {
            Chair();
            var result=UnityModelAgent.Run(root,"{'mode':'preview','instruction':'chair wider 10%',"+
                "'checks':[{'role':'furniture.back','preserve':true}]}");
            Assert.IsFalse((bool)result["accepted"]);
            Assert.IsNull(result["ticket"]);
            Assert.IsFalse((bool)result["validation"]["passed"]);
        }

        [Test]
        public void PreviewCannotOverwriteMeshChangedWithoutMovingBounds()
        {
            Chair();
            var preview=UnityModelAgent.Run(root,"{'mode':'preview','instruction':'chair wider 10%'}");
            var apply=new JObject { ["mode"]="apply",["ticket"]=preview["ticket"] }.ToString();
            var uv=mesh.uv;
            mesh.uv=uv.Select(v=>v+Vector2.one).ToArray();
            int count=root.scene.rootCount;
            StringAssert.Contains("changed",Assert.Throws<InvalidOperationException>(
                ()=>UnityModelAgent.Run(root,apply)).Message);
            mesh.uv=uv;
            Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,apply));
            Assert.AreEqual(count,root.scene.rootCount);
        }

        [Test]
        public void WholeGoalPreviewRevertsThenAppliesOnceAndOnlyReportsChangedParts()
        {
            Chair();
            Selection.activeGameObject=root;
            int count=root.scene.rootCount;
            var preview=UnityModelAgent.Run(root,"{'mode':'preview','instruction':'chair wider 10%'}");
            Assert.IsFalse((bool)preview["applied"]);
            Assert.AreEqual("target-fixed",(string)preview["selected"]);
            CollectionAssert.AreEquivalent(new[]{"furniture.seat","furniture.back"},
                preview["changes"].Select(p=>(string)p["after"]["role"]));
            Assert.AreEqual(2.2f,(float)preview["changes"][0]["after"]["size"][0],0.001f);
            Assert.AreEqual(count,root.scene.rootCount);
            Assert.AreSame(root,Selection.activeGameObject);
            var apply=new JObject { ["mode"]="apply",["ticket"]=preview["ticket"] }.ToString();
            var result=UnityModelAgent.Run(root,apply);
            try
            {
                Assert.IsTrue((bool)result["applied"]);
                Assert.IsTrue(JToken.DeepEquals(preview["after"],result["after"]));
                Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,apply));
            }
            finally { Undo.PerformUndo(); }
            Assert.AreEqual(count,root.scene.rootCount);
        }

        [Test]
        public void AgentExplainsUnrecoverableRegionsAndRestoresSelection()
        {
            mesh.triangles=new[]{0,1,2};
            Selection.activeGameObject=root;
            int count=root.scene.rootCount;
            var report=UnityModelAgent.Run(root,"{}");
            Assert.AreEqual(1,(int)report["diagnostics"]["counts"]["boundary"],report.ToString());
            var item=report["diagnostics"]["examples"][0];
            Assert.AreEqual("m0.raw",(string)item["focus"]);
            StringAssert.Contains("winding",(string)item["next"]);
            Assert.AreSame(root,Selection.activeGameObject);
            Assert.AreEqual(count,root.scene.rootCount);
        }

        [Test]
        public void OneAgentCallAnalyzesThenEditsAStaticSelectionWithNoIntermediateObjects()
        {
            Chair();
            int count=root.scene.rootCount;
            Selection.activeGameObject=root;
            var scan=UnityModelAgent.Run(root,"{}");
            Assert.IsFalse((bool)scan["applied"]);
            Assert.AreEqual(6,(int)scan["analysis"]["editableMeshes"]);
            Assert.AreEqual(5,(int)scan["analysis"]["contacts"]);
            Assert.AreEqual(count,root.scene.rootCount);
            Assert.AreSame(root,Selection.activeGameObject);
            Assert.IsNull(root.GetComponent<SceneReplay.Unity.UnityShapeModel>());
            var rejected=UnityModelAgent.Run(root,"{'mode':'edit','instruction':'chair wider 20%','minSilhouetteIoU':1}");
            Assert.IsFalse((bool)rejected["accepted"]);
            Assert.AreSame(root,Selection.activeGameObject);
            Assert.AreEqual(count,root.scene.rootCount);
            var result=UnityModelAgent.Run(root,"{'mode':'edit','instruction':'chair wider 15% then backrest taller 10%','review':true}");
            var copy=Selection.activeGameObject;
            try
            {
                Assert.AreEqual(4,result["attempts"].Count());
                Assert.IsTrue((bool)result["applied"],result.ToString());
                Assert.AreEqual(6,(int)result["after"]["meshCount"]);
                Assert.AreEqual("image/png",(string)result["review"]["mimeType"]);
                Assert.AreEqual(count+1,root.scene.rootCount);
                Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
                Undo.PerformUndo();
                Assert.IsTrue(copy==null);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [Test]
        public void HeightGoalRetriesFromGroundAndUndoesBothAttemptsTogether()
        {
            Chair();
            int count=root.scene.rootCount;
            var report=UnitySemanticModeling.Run(root,"backrest taller 10%");
            var copy=Selection.activeGameObject;
            try
            {
                Assert.IsTrue((bool)report["accepted"],report.ToString());
                Assert.AreEqual("quality",(string)report["attempts"][0]["reason"]);
                Assert.AreEqual("support",(string)report["attempts"][1]["strategy"]);
                Assert.AreEqual(count+1,root.scene.rootCount);
                var boxes=copy.GetComponentsInChildren<MeshRenderer>().Select(r=>r.bounds).ToArray();
                Assert.AreEqual(1.32f,boxes.Max(b=>b.size.y),0.0001f);
                Assert.AreEqual(0,boxes.Min(b=>b.min.y),0.0001f);
                Undo.PerformUndo();
                Assert.AreEqual(count,root.scene.rootCount);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [Test]
        public void LargeAssemblyUsesTwoExactSubstepsInsteadOfDroppingGoal()
        {
            Chair();
            root.transform.localScale=Vector3.one*8;
            var report=UnitySemanticModeling.Run(root,"chair wider 20%");
            var copy=Selection.activeGameObject;
            try
            {
                Assert.IsTrue((bool)report["accepted"],report.ToString());
                Assert.AreEqual("incremental",(string)report["attempts"][1]["strategy"]);
                Assert.AreEqual(19.2f,copy.GetComponentsInChildren<MeshRenderer>().Max(r=>r.bounds.size.x),0.001f);
            }
            finally { if (copy!=null && copy!=root) Object.DestroyImmediate(copy); }
        }

        [Test]
        public void CurvatureSeparatesCylinderCapsAndScalesAsInverseLength()
        {
            var source = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            try
            {
                var cylinder = source.GetComponent<MeshFilter>().sharedMesh;
                root.GetComponent<MeshFilter>().sharedMesh = mesh;
                float Measure(float radius)
                {
                    mesh.Clear();
                    mesh.CombineMeshes(new[] { new CombineInstance { mesh=cylinder,
                        transform=Matrix4x4.Scale(Vector3.one*radius) } });
                    var parts = UnityMeshRegions.Inspect(root,curvature:true)["regions"];
                    Assert.AreEqual(2,parts.Count(p=>(string)p["role"]=="surface.planar"),parts.ToString());
                    return (float)parts.Single(p=>(string)p["role"]=="surface.curved")["peakCurvature"];
                }
                var first = Measure(1);
                Assert.Greater(first,0);
                Assert.AreEqual(first/2,Measure(2),0.001f);
            }
            finally { Object.DestroyImmediate(source); }
        }

        [Test]
        public void MergedSupportRulesPredictActualLegPositionsBeforeReconstruction()
        {
            Chair();
            var predicted = UnityParameterGraph.Infer(root)["merged"];
            var rules = predicted["supportRules"].Where(r=>(string)r["axis"]=="x").ToArray();
            Assert.AreEqual(4,rules.Length);
            Assert.IsTrue(rules.All(r=>(bool)r["mirrored"]));
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
            var report = UnitySemanticModeling.Run(root,"chair wider 20%");
            Assert.IsTrue((bool)report["accepted"]);
            var copy = Selection.activeGameObject;
            try
            {
                var model = copy.GetComponent<SceneReplay.Unity.UnityShapeModel>();
                foreach (var rule in rules)
                {
                    Assert.IsTrue(model.TryGetTransform("m0."+(string)rule["target"],out var leg));
                    float expected = 2.4f*(float)rule["scale"]+(float)rule["offset"];
                    Assert.AreEqual(expected,leg.GetComponent<Renderer>().bounds.center.x,0.0001f);
                }
            }
            finally { Object.DestroyImmediate(copy); }
        }

        [Test]
        public void MissingSeatAbortsHybridAndRestoresSelection()
        {
            Selection.activeGameObject=root;
            int count = root.scene.rootCount;
            Assert.Throws<ArgumentException>(()=>UnitySemanticModeling.Run(root,"chair wider 20%"));
            Assert.AreEqual(count,root.scene.rootCount);
            Assert.AreSame(root,Selection.activeGameObject);
        }

        [Test]
        public void CageMovesOnlySelectedCornerIncludingAllSeams()
        {
            string request = "{'region':'r0','controls':[{'index':[2,2,2],'delta':[0,0.2,0]}]}";
            var preview = UnityCageEdit.Preview(root,request);
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
            UnityEditPreview.Apply(root,(string)preview["ticket"]);
            var next = root.GetComponent<MeshFilter>().sharedMesh.vertices;
            Assert.AreEqual(3,next.Where((v,i) => v!=mesh.vertices[i]).Count());
            Undo.PerformUndo();
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void CageRejectsBadHandleOrInversion()
        {
            Assert.Throws<ArgumentException>(() => UnityCageEdit.Preview(root,
                "{'region':'r0','controls':[{'index':[9,0,0],'delta':[0,1,0]}]}"));
            Assert.Throws<ArgumentException>(() => UnityCageEdit.Preview(root,
                "{'region':'r0','controls':[{'index':[2,2,2],'delta':[0,-3,0]}]}"));
        }

        [Test]
        public void VisualGateSeesChangesHiddenByAutomaticCameraFraming()
        {
            Chair();
            UnityNativeBinding.Bind(root);
            var result = UnityModelTask.Run(root,"{'steps':[{'instruction':'scale seat wider 50%'}],'minSilhouetteIoU':0.98}");
            Assert.IsTrue((bool)result["verification"]["passed"],result.ToString());
            Assert.IsFalse((bool)result["accepted"]);
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void HybridCopyPassesIdenticalFrameComparison()
        {
            Chair();
            var result = UnityModelTask.Run(root,"{'hybrid':true,'steps':[],'minSilhouetteIoU':0.99}");
            Assert.IsTrue((bool)result["accepted"],result.ToString());
            Assert.AreEqual(4,((JArray)result["silhouetteIoU"]).Count);
            Undo.PerformUndo();
        }

        [Test]
        public void AutomatedMeshPlanChecksViewsAndUndoesAllSteps()
        {
            Chair();
            UnityNativeBinding.Bind(root);
            var result = UnityModelTask.Run(root,"{'steps':[{'instruction':'scale backrest wider 5%'},{'instruction':'scale seat wider 5%'}]}");
            Assert.IsTrue((bool)result["accepted"],result.ToString());
            Assert.AreNotSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
            Undo.PerformUndo();
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void TaskRevertsRejectedAndInvalidPlans()
        {
            Chair();
            UnityNativeBinding.Bind(root);
            var result = UnityModelTask.Run(root,"{'steps':[{'instruction':'move r2 down 20cm'}]}");
            Assert.IsFalse((bool)result["accepted"],result.ToString());
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
            Assert.Throws<ArgumentException>(() => UnityModelTask.Run(root,
                "{'steps':[{'instruction':'move seat up 1cm'},{'unsupported':'x'}]}"));
            Assert.AreSame(mesh,root.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void HybridKeepsOpenGeometryExactlyAndProtectsAgainstOverwrite()
        {
            var indices = mesh.GetTriangles(1).Skip(3).ToArray();
            mesh.SetTriangles(indices,1);
            var original = mesh.vertices;
            var report = UnityHybridRecovery.Create(root);
            var result = Selection.activeGameObject;
            try
            {
                Assert.AreEqual(1,(int)report["parametric"],report.ToString());
                Assert.AreEqual(1,(int)report["preserved"]);
                Assert.AreEqual("parametric",(string)report["parts"][0]["mode"]);
                Assert.AreEqual("original",(string)report["parts"][1]["mode"]);
                Assert.AreEqual("m0.raw",(string)report["parts"][1]["target"]);
                var model = result.GetComponent<UnityShapeModel>();
                Assert.IsTrue(model.IsHybrid);
                Assert.IsTrue(model.TryGetTransform("m0.raw",out var raw));
                var copy = raw.GetComponent<MeshFilter>().sharedMesh;
                Assert.AreNotSame(mesh,copy);
                CollectionAssert.AreEqual(indices,copy.GetTriangles(1));
                Assert.IsEmpty(copy.GetTriangles(0));
                CollectionAssert.AreEqual(original,copy.vertices);
                CollectionAssert.AreEqual(mesh.uv,copy.uv);
                CollectionAssert.AreEqual(mesh.normals,copy.normals);
                Assert.Throws<ArgumentException>(() => UnityGeometryEdit.Run(result,"{'nodeId':'m0.raw'}"));
                var edit = UnityGeometryEdit.Run(result,"{'edits':[{'nodeId':'m0.r0','type':'lowpoly/sphere'}]}");
                UnityEditPreview.Apply(result,(string)JObject.Parse(edit)["ticket"]);
                CollectionAssert.AreEqual(indices,copy.GetTriangles(1));
                Undo.PerformUndo();
            }
            finally { Undo.PerformUndo(); }
            Assert.IsTrue(result == null);
            CollectionAssert.AreEqual(original,mesh.vertices);
        }

        [Test]
        public void HybridPreservesWholeColoredMeshAndNestedTransforms()
        {
            mesh.colors = Enumerable.Repeat(Color.red,mesh.vertexCount).ToArray();
            var child = GameObject.CreatePrimitive(PrimitiveType.Cube);
            child.transform.SetParent(root.transform,false);
            child.transform.localPosition = Vector3.up*3;
            child.transform.localRotation = Quaternion.Euler(0,27,0);
            var report = UnityHybridRecovery.Create(root);
            var result = Selection.activeGameObject;
            try
            {
                Assert.AreEqual(1,(int)report["parametric"]);
                Assert.AreEqual(2,(int)report["preserved"]);
                var model = result.GetComponent<UnityShapeModel>();
                Assert.IsTrue(model.TryGetTransform("m0.raw",out var raw));
                Assert.IsTrue(model.TryGetTransform("m1",out var t));
                Assert.AreEqual(child.transform.localToWorldMatrix,t.localToWorldMatrix);
                CollectionAssert.AreEqual(mesh.colors,raw.GetComponent<MeshFilter>().sharedMesh.colors);
            }
            finally { Undo.PerformUndo(); }
        }

        [Test]
        public void TaperedBoxRecoversIndependentSectionDimensions()
        {
            var points = mesh.vertices;
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i];
                if (p.y == 0.5f && i < points.Length/2)
                    points[i] = new Vector3(p.x*0.6f,p.y,p.z*0.3f);
            }
            mesh.vertices = points;
            var report = UnityPrimitiveFit.Run(root,report:true);
            var row = report["parts"][0];
            Assert.AreEqual("lowpoly/frustum",(string)row["type"],report.ToString());
            Assert.AreEqual(0.6f,(float)row["parameters"]["topWidth"],0.0001f);
            Assert.AreEqual(0.3f,(float)row["parameters"]["topDepth"],0.0001f);
            var copy = UnitySceneAssets.Create(UnityPrimitiveFit.Run(root).ToString());
            try
            {
                Assert.IsTrue(copy.GetComponent<UnityShapeModel>().TryGetTransform("r0",out var target));
                var vertices = target.GetComponent<MeshFilter>().sharedMesh.vertices;
                Assert.AreEqual(0.3f,vertices.Where(v => v.y > 0).Max(v => v.x),0.0001f);
                Assert.AreEqual(0.5f,vertices.Where(v => v.y < 0).Max(v => v.x),0.0001f);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        [Test]
        public void HardSurfaceEditMovesSeamCopiesOnASingleSolid()
        {
            var source = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                var rows = UnityMeshRegions.Inspect(source, surfaces: true)["regions"];
                Assert.AreEqual(6, rows.Count());
                var top = rows.Single(r => (string)r["role"] == "surface.top");
                var doc = new JObject { ["surface"] = top["id"], ["translate"] = new JArray(0,0.25f,0) };
                var preview = UnityRegionEdit.Preview(source,doc.ToString());
                UnityEditPreview.Apply(source,(string)preview["ticket"]);
                var copy = source.GetComponent<MeshFilter>().sharedMesh;
                Assert.AreEqual(12, copy.vertices.Count(v => v.y == 0.75f));
                Assert.AreEqual(1, (int)UnityMeshRegions.Inspect(source)["total"]);
                Assert.AreEqual(0, (int)UnityPrimitiveFit.Run(source,report:true)["rejected"]);
                Undo.PerformUndo();
                Assert.AreEqual(1,source.GetComponent<MeshFilter>().sharedMesh.bounds.size.y);
            }
            finally { Object.DestroyImmediate(source); }
        }

        [Test]
        public void PersistentCopiesRewireCollidersAndUndoLeavesAssetAvailable()
        {
            var collider = root.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            var result = UnityGeneratedModelAssetStore.PersistSelection(root);
            string path = (string)result["asset"];
            try
            {
                Assert.AreEqual(path, AssetDatabase.GetAssetPath(collider.sharedMesh));
                Assert.AreSame(root.GetComponent<MeshFilter>().sharedMesh, collider.sharedMesh);
                Assert.AreEqual(0, (int)UnityGeneratedModelAssetStore.PersistSelection(root)["changed"]);
                Undo.PerformUndo();
                Assert.AreSame(mesh, collider.sharedMesh);
                Assert.AreSame(mesh, root.GetComponent<MeshFilter>().sharedMesh);
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Mesh>(path));
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void SilhouetteIterationsImproveAndStopAtAnExactMatch()
        {
            Chair();
            var initial = UnityRegionEdit.Preview(root, "{'region':'r2','scale':[0.5,1,1]}");
            UnityEditPreview.Apply(root, (string)initial["ticket"]);
            const string request = "{'region':'r2','reference':'r3','passes':6}";
            var plan = UnitySilhouetteFit.Preview(root, request);
            Assert.Greater(((JArray)plan["steps"]).Count, 1, plan.ToString());
            Assert.Greater((float)plan["after"], (float)plan["before"]);
            Assert.AreEqual(1f, (float)plan["after"]);
            UnityEditPreview.Apply(root, (string)plan["ticket"]);
            Assert.IsNull(UnitySilhouetteFit.Preview(root, request)["ticket"]);
            Undo.PerformUndo();
            Undo.PerformUndo();
            Assert.AreSame(mesh, root.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void SilhouetteBudgetRejectsUnboundedPasses()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => UnitySilhouetteFit.Preview(root, "{'passes':9}"));
        }

        [Test]
        public void BilingualRequestsResolveGeometryAndPreviewOnly()
        {
            Chair();
            var plan = UnityModelPlanner.Plan(root, "把靠背向上移动5厘米");
            Assert.AreEqual(0.05f, (float)plan["edit"]["translate"][1], 0.0001f);
            Assert.AreEqual("r1", (string)plan["edit"]["region"]);
            Assert.AreSame(mesh, root.GetComponent<MeshFilter>().sharedMesh);
            var english = UnityModelPlanner.Plan(root, "move backrest up 50mm");
            Assert.AreEqual((float)plan["edit"]["translate"][1], (float)english["edit"]["translate"][1], 0.0001f);
            var width = UnityModelPlanner.Plan(root, "把椅面加宽10%");
            UnityEditPreview.Apply(root, (string)width["ticket"]);
            Assert.AreEqual(2.2f, (float)UnityMeshRegions.Inspect(root)["regions"][0]["size"][0], 0.001f);
            Undo.PerformUndo();
        }

        [Test]
        public void PlannerRefusesAmbiguousAndTrailingInstructions()
        {
            Chair();
            Assert.Throws<ArgumentException>(() => UnityModelPlanner.Plan(root, "move leg up 1cm"));
            Assert.Throws<ArgumentException>(() => UnityModelPlanner.Plan(root, "move seat up 1cm and delete"));
        }

        [Test]
        public void MirroredLegChangesRemainSymmetric()
        {
            Chair();
            var pairs = UnityRegionSymmetry.Inspect(root);
            Assert.AreEqual(2, ((JArray)pairs["pairs"]).Count, pairs.ToString());
            var plan = UnityRegionEdit.Preview(root, "{'region':'r2','mirrorX':true,'translate':[-0.1,0,0]}");
            UnityEditPreview.Apply(root, (string)plan["ticket"]);
            var rows = UnityMeshRegions.Inspect(root)["regions"];
            Assert.AreEqual(-0.9f, (float)rows[2]["center"][0], 0.001f);
            Assert.AreEqual(0.9f, (float)rows[3]["center"][0], 0.001f);
            Undo.PerformUndo();
        }

        [Test]
        public void UnpairedPanelCannotTriggerLinkedEdit()
        {
            Chair();
            Assert.Throws<ArgumentException>(() =>
                UnityRegionEdit.Preview(root, "{'region':'r0','mirrorX':true,'translate':[1,0,0]}"));
        }

        [Test]
        public void ChairReconstructionCompilesWithMatchingBounds()
        {
            Chair();
            var report = UnityPrimitiveFit.Run(root, report: true);
            Assert.AreEqual(0, (int)report["rejected"], report.ToString());
            var copy = UnitySceneAssets.Create(UnityPrimitiveFit.Run(root).ToString());
            try
            {
                var filters = copy.GetComponentsInChildren<MeshFilter>();
                Assert.AreEqual(6, filters.Length);
                var bounds = filters[0].GetComponent<Renderer>().bounds;
                foreach (var filter in filters) bounds.Encapsulate(filter.GetComponent<Renderer>().bounds);
                Assert.Less((mesh.bounds.size - bounds.size).magnitude, 0.0001f);
                Assert.Less((mesh.bounds.center - bounds.center).magnitude, 0.0001f);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        [Test]
        public void RotatedBoxUsesOrientedFitAndOpenFacesAreRejected()
        {
            var points = mesh.vertices;
            for (int i = 0; i < points.Length; i++) points[i] = Quaternion.Euler(0,31,0)*points[i];
            mesh.vertices = points;
            var report = UnityPrimitiveFit.Run(root, report: true);
            Assert.AreEqual(0, (int)report["rejected"], report.ToString());
            Assert.Less((float)report["parts"][0]["rms"], 0.0001f);
            mesh.SetTriangles(mesh.GetTriangles(0).Skip(3).ToArray(), 0);
            Assert.Throws<ArgumentException>(() => UnityPrimitiveFit.Run(root));
        }

        [Test]
        public void RegionPreviewIsCopyOnWriteAndUndoRestoresMeshAndCollider()
        {
            Chair();
            var collider = root.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            var filter = root.GetComponent<MeshFilter>();
            var before = mesh.vertices;
            var plan = UnityRegionEdit.Preview(root, "{'region':'r1','translate':[0,0.25,0]}");
            Assert.AreSame(mesh, filter.sharedMesh);
            UnityEditPreview.Apply(root, (string)plan["ticket"]);
            var copy = filter.sharedMesh;
            Assert.AreNotSame(mesh, copy);
            Assert.AreSame(copy, collider.sharedMesh);
            Assert.AreEqual(24, copy.vertices.Where((p,i) => p != before[i]).Count());
            CollectionAssert.AreEqual(before, mesh.vertices);
            Undo.PerformUndo();
            Assert.AreSame(mesh, filter.sharedMesh);
            Assert.AreSame(mesh, collider.sharedMesh);
        }

        [Test]
        public void VertexPreviewRejectsInvalidAndStaleInput()
        {
            Assert.Throws<ArgumentException>(() => UnityRegionEdit.Preview(root, "{'vertices':[-1]}"));
            Assert.Throws<ArgumentException>(() => UnityRegionEdit.Preview(root, "{'region':'r0','scale':[0,1,1]}"));
            var plan = UnityRegionEdit.Preview(root, "{'vertices':[0],'translate':[0.01,0,0]}");
            var v = mesh.vertices;
            v[1] += Vector3.up;
            mesh.vertices = v;
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, (string)plan["ticket"]));
        }

        [Test]
        public void UnnamedSingleMaterialChairGetsStructuralRolesAndSelectableParts()
        {
            Chair();
            var rows = UnityMeshRegions.Inspect(root)["regions"];
            Assert.AreEqual("furniture.seat", (string)rows[0]["role"], rows.ToString());
            Assert.AreEqual("furniture.back", (string)rows[1]["role"]);
            Assert.AreEqual(4, rows.Count(r => (string)r["role"] == "furniture.leg"));
            UnityMeshRegions.Split(root);
            var report = JObject.Parse(UnityPartRecognition.Report(Selection.activeGameObject));
            Assert.AreEqual(4, (int)report["counts"]["furniture.leg"]);
            Undo.PerformUndo();
        }

        [Test]
        public void AmbiguousCubesStayUnknown()
        {
            Assert.AreEqual("unknown", (string)UnityMeshRegions.Inspect(root)["regions"][0]["role"]);
        }

        [Test]
        public void HardEdgesWeldButCornerContactDoesNot()
        {
            var scan = UnityMeshRegions.Inspect(root);
            Assert.AreEqual(2, (int)scan["total"]);
            Assert.AreEqual(12, (int)scan["regions"][0]["triangles"]);
            Assert.AreEqual(1, (int)scan["regions"][1]["slots"][0]);
            Assert.IsTrue(JToken.DeepEquals(scan, UnityMeshRegions.Inspect(root)));
        }

        [Test]
        public void SplitCompactsChannelsAndUndoesWithoutTouchingSource()
        {
            UnityMeshRegions.Split(root);
            var created = Selection.activeGameObject;
            Assert.AreEqual(2, created.transform.childCount);
            foreach (var filter in created.GetComponentsInChildren<MeshFilter>())
            {
                Assert.AreEqual(mesh.vertexCount / 2, filter.sharedMesh.vertexCount);
                Assert.AreEqual(mesh.uv.Length / 2, filter.sharedMesh.uv.Length);
                Assert.AreEqual(Vector3.one, filter.sharedMesh.bounds.size);
            }
            Undo.PerformUndo();
            Assert.IsTrue(created == null);
            Assert.AreSame(mesh, root.GetComponent<MeshFilter>().sharedMesh);
        }
    }
}
