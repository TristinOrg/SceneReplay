using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class ProfileRecoveryTests
    {
        private GameObject root, rebuilt;
        private Mesh source;
        private UnityEngine.Object previous;

        [SetUp]
        public void Setup()
        {
            previous = UnityEditor.Selection.activeObject;
            root = new GameObject("Merged",typeof(MeshFilter),typeof(MeshRenderer));
            root.GetComponent<MeshFilter>().sharedMesh = source = new Mesh();
        }

        [TearDown]
        public void Cleanup()
        {
            UnityEditor.Selection.activeObject = previous;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(source);
            if (rebuilt != null) Object.DestroyImmediate(rebuilt);
        }

        private void Prism()
        {
            var outline = new[] { new Vector2(0,0),new Vector2(2,0),new Vector2(2,1),
                new Vector2(1,1),new Vector2(1,2),new Vector2(0,2) };
            var q = Quaternion.Euler(21,33,13);
            source.vertices = new[] { -0.3f,0.3f }.SelectMany(z => outline.Select(p =>
                q*new Vector3(p.x,p.y,z)+Vector3.right*2)).ToArray();
            var cap = new[] { 0,1,3,1,2,3,0,3,5,3,4,5 };
            var sides = Enumerable.Range(0,6).SelectMany(i =>
            {
                int j = (i+1)%6;
                return new[] { i,j,j+6,i,j+6,i+6 };
            });
            source.triangles = cap.Reverse().Concat(cap.Select(i => i+6)).Concat(sides).ToArray();
        }

        private void Vase()
        {
            var radii = new[] { 1f, 0.45f, 0.86f, 0.3f };
            var rotation = Quaternion.Euler(15,28,37);
            var vertices = new System.Collections.Generic.List<Vector3>();
            var indices = new System.Collections.Generic.List<int>();
            for (int j = 0; j < radii.Length; j++)
            for (int k = 0; k < 12; k++)
            {
                float angle = k*Mathf.PI/6;
                vertices.Add(rotation*new Vector3(Mathf.Cos(angle)*radii[j],j,Mathf.Sin(angle)*radii[j]));
                int a = j*12+k, b = j*12+(k+1)%12;
                if (j < 3) indices.AddRange(new[] { b,a,a+12,b,a+12,b+12 });
                if (j == 0) indices.AddRange(new[] {48,a,b,49,b+36,a+36});
            }
            vertices.Add(Vector3.zero);
            vertices.Add(rotation*Vector3.up*3);
            source.vertices = vertices.ToArray();
            source.triangles = indices.ToArray();
        }

        [Test]
        public void ColoredProfileRequiresSourceCorrespondenceBeforeRankingAndAfterEdit()
        {
            Prism();
            source.colors = source.vertices.Select((p,i)=>new Color(i/12f,0.5f,0.3f)).ToArray();
            var report=UnityHybridRecovery.Create(root);
            rebuilt=UnityEditor.Selection.activeGameObject;
            var row=report["parts"][0];
            Assert.AreEqual("source",(string)row["surface"],row.ToString());
            Assert.IsTrue(row["candidates"].Any(c=>(bool?)c["correspondence"]==true));
            var filter=rebuilt.GetComponentInChildren<MeshFilter>();
            var original=filter.sharedMesh;
            CollectionAssert.AreEquivalent(source.colors,original.colors);
            var plan=JObject.Parse(UnityGeometryEdit.Run(rebuilt,
                "{'edits':[{'nodeId':'m0.r0','parameters':{'profileDepth':0.83}}]}"));
            UnityEditPreview.Apply(rebuilt,(string)plan["ticket"]);
            Assert.AreEqual(0.83f,filter.sharedMesh.bounds.size.z,0.001f);
            CollectionAssert.AreEqual(original.colors,filter.sharedMesh.colors);
            CollectionAssert.AreEqual(original.triangles,filter.sharedMesh.triangles);
            UnityEditor.Undo.PerformUndo();
            Assert.AreSame(original,filter.sharedMesh);
        }

        [Test]
        public void RecoversVariablePolygonSectionsFromStrips()
        {
            var node = new ShapeNode("shell","Shell","lowpoly/profile-cage");
            foreach (float z in new[] {-1f,0f,1f})
                node.ProfileCageSections.Add(new(z,new ForgeVector2[] {
                    new(-1,-1),new(1,-1),new(1-z*z*0.5f,1),new(-1,1+0.3f*z) }));
            rebuilt = UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Shell",node)));
            var row = UnityPrimitiveFit.Run(rebuilt,report:true)["parts"][0];
            Assert.AreEqual("lowpoly/profile-cage",(string)row["type"],row.ToString());
            Assert.AreEqual(3,(int)row["sections"]);
            Assert.AreEqual(4,(int)row["points"]);
        }

        [Test]
        public void RankingReportsMeasuredLossWithoutLeavingCandidates()
        {
            Vase();
            int count = root.scene.rootCount;
            var row = UnityPrimitiveFit.Run(root,report:true)["parts"][0];
            Assert.AreEqual("lowest verified loss",(string)row["decision"]);
            Assert.Less((float)row["loss"],0.01f);
            Assert.AreEqual(4,row["candidates"][0]["views"].Count());
            Assert.AreEqual(count,root.scene.rootCount);
        }

        [Test]
        public void BentCableRoundTripsCenterlineAndProfile()
        {
            var node = new ShapeNode("wire","Wire","lowpoly/profile-sweep");
            for (int i=0;i<12;i++)
                node.Profile.Add(new(0.1f*Mathf.Cos(i*Mathf.PI/6),0.1f*Mathf.Sin(i*Mathf.PI/6)));
            node.Path.Add(new(0,0,0)); node.Path.Add(new(0,1,0));
            node.Path.Add(new(0.4f,1.8f,0.2f)); node.Path.Add(new(1.4f,2,0.4f));
            var wire = UnitySceneAssets.Create(new ShapeJsonSerializer().Serialize(new ShapeDefinition("Wire",node)));
            try
            {
                var row = UnityPrimitiveFit.Run(wire,report:true)["parts"][0];
                Assert.AreEqual("lowpoly/profile-sweep",(string)row["type"],row.ToString());
                Assert.AreEqual(4,row["path"].Count());
                rebuilt = UnitySceneAssets.Create(UnityPrimitiveFit.Run(wire).ToString());
                var positions = rebuilt.GetComponentInChildren<MeshFilter>().sharedMesh.vertices;
                foreach (var p in wire.GetComponentInChildren<MeshFilter>().sharedMesh.vertices)
                    Assert.Less(positions.Min(q => (q-p).magnitude),0.0001f);
            }
            finally { Object.DestroyImmediate(wire); }
        }

        [Test]
        public void MultiMaterialPrismRetainsTextureAndUvThroughDepthChange()
        {
            Prism();
            var triangles = source.triangles;
            source.subMeshCount = 2;
            source.SetTriangles(triangles.Take(24).ToArray(),0);
            source.SetTriangles(triangles.Skip(24).ToArray(),1);
            source.uv = source.vertices.Select(v => new Vector2(v.x,v.y)).ToArray();
            var material = new Material(Shader.Find("Standard"));
            material.mainTexture = Texture2D.whiteTexture;
            root.GetComponent<MeshRenderer>().sharedMaterials = new[] { material,material };
            try
            {
                var report = UnityHybridRecovery.Create(root);
                rebuilt = UnityEditor.Selection.activeGameObject;
                Assert.AreEqual("source",(string)report["parts"][0]["surface"],report.ToString());
                var filter = rebuilt.GetComponentInChildren<MeshFilter>();
                var old = filter.sharedMesh;
                CollectionAssert.AreEquivalent(source.uv,old.uv);
                string edit = "{'edits':[{'nodeId':'m0.r0','parameters':{'profileDepth':0.8}}]}";
                UnityEditPreview.Apply(rebuilt,(string)JObject.Parse(UnityGeometryEdit.Run(rebuilt,edit))["ticket"]);
                Assert.AreEqual(0.8f,filter.sharedMesh.bounds.size.z,0.001f);
                CollectionAssert.AreEqual(old.uv,filter.sharedMesh.uv);
                CollectionAssert.AreEqual(old.GetTriangles(1),filter.sharedMesh.GetTriangles(1));
                Assert.AreSame(material,filter.GetComponent<MeshRenderer>().sharedMaterials[1]);
                UnityEditor.Undo.PerformUndo();
                Assert.AreSame(old,filter.sharedMesh);
                var renderer=filter.GetComponent<MeshRenderer>();
                CollectionAssert.AreEqual(new[]{material,material},renderer.sharedMaterials);
                var manifest=rebuilt.GetComponentInChildren<UnityShapeAppearanceManifest>();
                Assert.IsNotNull(manifest);
                manifest.Apply();
                CollectionAssert.AreEqual(new[]{material,material},renderer.sharedMaterials);
                Assert.IsFalse(renderer.HasPropertyBlock());
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void OpenPrismReportsSingleBoundaryAndNoHandle()
        {
            Prism();
            var closed = UnityMeshTopology.Inspect(root);
            Assert.AreEqual(2,(int)closed["euler"]);
            Assert.IsTrue((bool)closed["closed"]);
            source.triangles = source.triangles.Skip(12).ToArray();
            var report = UnityMeshTopology.Inspect(root);
            Assert.AreEqual(6,(int)report["boundaryEdges"]);
            Assert.AreEqual(0,(int)report["handles"]);
            Assert.AreEqual(8,(float)report["boundaryLoops"][0]["perimeter"],0.001f);
        }

        [Test]
        public void ReversedFaceExposesThreeOrientationConflicts()
        {
            Prism();
            var indices = source.triangles;
            Array.Reverse(indices,0,3);
            source.triangles = indices;
            var report = UnityMeshTopology.Inspect(root);
            Assert.IsFalse((bool)report["closed"]);
            Assert.AreEqual(3,(int)report["windingConflicts"]);
            Assert.IsNull((int?)report["handles"]);
        }

        [Test]
        public void TiltedVaseRecoversFourRadiiAndPhase()
        {
            Vase();
            var fit = UnityPrimitiveFit.Run(root,report:true)["parts"][0];
            Assert.AreEqual("lowpoly/lathe-profile",(string)fit["type"],fit.ToString());
            Assert.AreEqual(4,(int)fit["points"]);
            Assert.AreEqual(12,(int)fit["parameters"]["radialSegments"]);
            rebuilt = UnitySceneAssets.Create(UnityPrimitiveFit.Run(root).ToString());
            var filter = rebuilt.GetComponentInChildren<MeshFilter>();
            var points = filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray();
            foreach (var p in source.vertices) Assert.Less(points.Min(v => (p-v).magnitude),0.0001f);
        }

        [Test]
        public void IrregularRingIsNotSilentlyRevolved()
        {
            Vase();
            var points = source.vertices;
            points[15] += Vector3.right*0.2f;
            source.vertices = points;
            Assert.AreEqual(1,(int)UnityPrimitiveFit.Run(root,report:true)["rejected"]);
        }

        [Test]
        public void RotatedConcavePrismRecoversOutlineAndDepth()
        {
            Prism();
            var fit = UnityPrimitiveFit.Run(root,report:true)["parts"][0];
            Assert.AreEqual("lowpoly/extruded-profile",(string)fit["type"],fit.ToString());
            Assert.AreEqual(6,(int)fit["points"]);
            Assert.AreEqual(0.6f,(float)fit["parameters"]["profileDepth"],0.0001f);
            rebuilt = UnitySceneAssets.Create(UnityPrimitiveFit.Run(root).ToString());
            var filter = rebuilt.GetComponentInChildren<MeshFilter>();
            var points = filter.sharedMesh.vertices.Select(filter.transform.TransformPoint).ToArray();
            foreach (var p in source.vertices) Assert.Less(points.Min(v => (p-v).magnitude),0.0001f);
        }

        [Test]
        public void MissingCapCannotBecomeSolid()
        {
            Prism();
            source.triangles = source.triangles.Skip(3).ToArray();
            Assert.Throws<ArgumentException>(() => UnityPrimitiveFit.Run(root));
        }
    }
}
