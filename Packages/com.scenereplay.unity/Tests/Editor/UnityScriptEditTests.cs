using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public class UnityScriptEditTests
    {
        GameObject root;
        MeshFilter filter;
        Mesh source;
        string stamp;

        [SetUp]
        public void SetUp()
        {
            root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            filter = root.GetComponent<MeshFilter>();
            source = filter.sharedMesh;
            root.AddComponent<MeshCollider>().sharedMesh = source;
            stamp = UnitySelectionStamp.Capture(root);
        }

        [TearDown]
        public void TearDown()
        {
            Undo.ClearAll();
            Object.DestroyImmediate(root);
        }

        static readonly UnityScriptEdit.ExpectedPosition Stretch = UnityScriptEdit.Stretch(1, 1.2f);

        static bool Edit(GameObject local)
        {
            var mesh = local.GetComponent<MeshFilter>().sharedMesh;
            var v = mesh.vertices;
            for (int i = 0; i < v.Length; i++) if (v[i].y > 0) v[i].y += .2f;
            mesh.vertices = v;
            return true;
        }

        static string Ticket(string json) => (string)JObject.Parse(json)["ticket"];

        [Test]
        public void ScriptRunsOnlyOnCopyAndReplaysCheckedDataWithLinkedCollider()
        {
            int calls = 0;
            GameObject trial = null;
            var preview = UnityScriptEdit.Preview(root, null, go =>
            {
                calls++;
                trial = go;
                Assert.AreNotSame(source, go.GetComponent<MeshFilter>().sharedMesh);
                Assert.True(EditorSceneManager.IsPreviewScene(go.scene));
                return Edit(go);
            }, Stretch);
            Assert.True(trial == null);
            Assert.AreEqual(12, (int)JObject.Parse(preview)["changes"][0]["changedVertices"]);
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            string ticket = Ticket(preview);
            UnityEditPreview.Apply(root, ticket);
            void Check()
            {
                Assert.AreEqual(1, calls);
                Assert.AreEqual(1.2f, filter.sharedMesh.bounds.size.y, 1e-6f);
                Assert.AreSame(filter.sharedMesh, root.GetComponent<MeshCollider>().sharedMesh);
                Assert.AreEqual(1, source.bounds.size.y);
            }
            Check();
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            Undo.PerformUndo();
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            Undo.PerformRedo();
            Check();
            Undo.PerformUndo();
        }

        [Test]
        public void TopAnchoredFloorAndFittedBoxShareOneUserUndo()
        {
            var box = root.GetComponent<BoxCollider>();
            Assert.AreEqual(source.bounds, new Bounds(box.center, box.size));
            bool Thicken(GameObject local)
            {
                var mesh = local.GetComponent<MeshFilter>().sharedMesh;
                var points = mesh.vertices;
                for (int i = 0; i < points.Length; i++)
                    if (points[i].y < 0) points[i].y -= .2f;
                mesh.vertices = points;
                return true;
            }
            var preview = UnityScriptEdit.Preview(root, null, Thicken, (bounds, point) =>
            {
                point.y = bounds.max.y + (point.y - bounds.max.y) * 1.2f;
                return point;
            }, refitBox: true);
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            var change = JObject.Parse(preview)["changes"][0];
            Assert.AreEqual(-.1f, (float)change["box"]["afterCenter"][1], 1e-6f);
            Assert.AreEqual(1, UnityEditPreview.Apply(root, Ticket(preview)));

            void Check()
            {
                var bounds = filter.sharedMesh.bounds;
                Assert.AreEqual(.5f, bounds.max.y, 1e-6f);
                Assert.AreEqual(-.7f, bounds.min.y, 1e-6f);
                Assert.AreEqual(bounds, new Bounds(box.center, box.size));
                Assert.AreSame(filter.sharedMesh, root.GetComponent<MeshCollider>().sharedMesh);
            }
            Check();
            Undo.PerformUndo();
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            Undo.PerformRedo();
            Check();
            Undo.PerformUndo();
        }

        [Test]
        public void DefaultKeepsPrimitiveBoxAndOptInRejectsLateChanges()
        {
            var box = root.GetComponent<BoxCollider>();
            var preview = UnityScriptEdit.Preview(root, null, Edit, Stretch);
            Assert.IsNull(JObject.Parse(preview)["changes"][0]["box"]);
            UnityEditPreview.Apply(root, Ticket(preview));
            Assert.AreEqual(source.bounds, new Bounds(box.center, box.size));
            Undo.PerformUndo();

            string ticket = Ticket(UnityScriptEdit.Preview(root, null, Edit, Stretch, refitBox: true));
            box.center = Vector3.left;
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            Assert.AreEqual(Vector3.left, box.center);
            Assert.AreSame(source, filter.sharedMesh);
            box.center = Vector3.zero;
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LatePhysicsChangesSpendTheTicketWithoutRefitting(bool changeMaterial)
        {
            var box = root.GetComponent<BoxCollider>();
            var material = new PhysicMaterial("User choice");
            try
            {
                string ticket = Ticket(UnityScriptEdit.Preview(root, null, Edit, Stretch, refitBox: true));
                if (changeMaterial) box.sharedMaterial = material;
                else box.contactOffset += .025f;
                float offset = box.contactOffset;
                Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
                Assert.AreSame(source, filter.sharedMesh);
                Assert.AreEqual(source.bounds, new Bounds(box.center, box.size));
                Assert.AreEqual(offset, box.contactOffset);
                if (changeMaterial) Assert.AreSame(material, box.sharedMaterial);
                Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void BoxRefitRequiresVolume()
        {
            bool Flatten(GameObject go)
            {
                var mesh = go.GetComponent<MeshFilter>().sharedMesh;
                mesh.vertices = mesh.vertices.Select(p => new Vector3(p.x, 0, p.z)).ToArray();
                return true;
            }
            Assert.Throws<InvalidOperationException>(() => UnityScriptEdit.Preview(root, null, Flatten,
                (_, p) => new Vector3(p.x, 0, p.z), refitBox: true));
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
        }

        [TestCase("missing")]
        [TestCase("size")]
        [TestCase("offset")]
        [TestCase("trigger")]
        [TestCase("disabled")]
        [TestCase("compound")]
        public void UnsafeRefitRequestsStopBeforeRunningTheScript(string reason)
        {
            var box = root.GetComponent<BoxCollider>();
            switch (reason)
            {
                case "missing": Object.DestroyImmediate(box); break;
                case "size": box.size *= .9f; break;
                case "offset": box.center = Vector3.up * 1e-6f; break;
                case "trigger": box.isTrigger = true; break;
                case "disabled": box.enabled = false; break;
                case "compound": root.AddComponent<BoxCollider>(); break;
            }
            string before = UnitySelectionStamp.Capture(root);
            int calls = 0;
            var error = Assert.Throws<ArgumentException>(() =>
                UnityScriptEdit.Preview(root, null, go => { calls++; return Edit(go); }, Stretch, refitBox: true));
            Assert.AreEqual("refitBox", error.ParamName);
            Assert.AreEqual(0, calls);
            Assert.AreEqual(before, UnitySelectionStamp.Capture(root));
        }

        [TestCase(5.96e-8f, true)]
        [TestCase(1e-6f, false)]
        public void PivotRoundoffDoesNotPermitDriftOnPinnedAxis(float delta, bool accepted)
        {
            bool Trial(GameObject go)
            {
                Edit(go);
                var mesh = go.GetComponent<MeshFilter>().sharedMesh;
                var v = mesh.vertices;
                v[0].x += delta;
                mesh.vertices = v;
                return true;
            }
            string Preview() => UnityScriptEdit.Preview(root, null, Trial, Stretch);
            if (accepted) Assert.IsNotEmpty(Ticket(Preview()));
            else Assert.Throws<InvalidOperationException>(() => Preview());
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
        }

        [TestCase("partial")]
        [TestCase("uv")]
        [TestCase("faces")]
        [TestCase("normals")]
        [TestCase("tangents")]
        [TestCase("pose")]
        [TestCase("refuse")]
        [TestCase("abort")]
        [TestCase("noop")]
        public void BadTrialCannotProduceTicketOrChangeSource(string fault)
        {
            string old = Ticket(UnityScriptEdit.Preview(root, null, Edit, Stretch));
            Mesh input = null;
            bool Broken(GameObject go)
            {
                input = go.GetComponent<MeshFilter>().sharedMesh;
                if (fault == "noop") return true;
                Edit(go);
                switch (fault)
                {
                    case "partial":
                        var v = input.vertices;
                        v[0] = Vector3.zero;
                        input.vertices = v;
                        break;
                    case "normals": input.normals = new Vector3[input.vertexCount]; break;
                    case "tangents": input.tangents = new Vector4[input.vertexCount]; break;
                    case "uv": input.uv = null; break;
                    case "faces": input.triangles = input.triangles.Reverse().ToArray(); break;
                    case "pose": go.transform.position = Vector3.one; break;
                    case "refuse": return false;
                    case "abort": throw new InvalidOperationException("interrupted");
                }
                return true;
            }
            Assert.Throws<InvalidOperationException>(() => UnityScriptEdit.Preview(root, null, Broken, Stretch));
            Assert.True(input == null);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, old));
            Assert.AreEqual(stamp, UnitySelectionStamp.Capture(root));
            Assert.AreSame(source, filter.sharedMesh);
        }

        [Test]
        public void RoleFollowsRenamedReorderedPartButRefusesChangedBinding()
        {
            var wanted = Object.Instantiate(root, root.transform);
            wanted.name = root.name;
            UnityNativeBinding.Bind(root);
            var model = root.GetComponent<UnityShapeModel>();
            Assert.True(model.TryGetNodeId(wanted.transform, out var child));
            Assert.True(model.TryGetNodeId(root.transform, out var parent));
            var role = new JObject { ["role"] = "support" };
            string Preview() => Ticket(UnityScriptEdit.Preview(root, role, Edit, Stretch));
            Assert.Throws<ArgumentException>(() => Preview());
            void Mark(string id) => UnityPartRecognition.Annotate(root, new JObject { [id] = "support" }.ToString());
            Mark(child);
            wanted.name = "Renamed";
            var decoy = GameObject.CreatePrimitive(PrimitiveType.Cube);
            decoy.transform.SetParent(root.transform);
            decoy.transform.SetAsFirstSibling();
            var protect = UnitySelectionStamp.Capture(decoy);
            UnityEditPreview.Apply(root, Preview());
            Assert.AreNotSame(source, wanted.GetComponent<MeshFilter>().sharedMesh);
            Assert.AreSame(source, filter.sharedMesh);
            Assert.AreEqual(protect, UnitySelectionStamp.Capture(decoy));
            Undo.PerformUndo();
            string old = Preview();
            Mark(parent);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, old));
            Assert.Throws<ArgumentException>(() => Preview());
            Assert.Throws<ArgumentException>(() => UnityScriptEdit.Preview(root, null, Edit, Stretch));
            Assert.AreSame(source, filter.sharedMesh);
        }

        [TestCase("ok")]
        [TestCase("reject")]
        [TestCase("exception")]
        [TestCase("lateCollider")]
        [TestCase("stale")]
        public void AtomicBatchHasOneUndoOrRestoresAllWrites(string outcome)
        {
            var group = new GameObject("Assembly");
            root.transform.SetParent(group.transform);
            var other = Object.Instantiate(root, group.transform);
            var second = other.GetComponent<MeshFilter>();
            var linked = other.GetComponent<MeshCollider>();
            var before = UnitySelectionStamp.Capture(group);
            int calls = 0;
            bool Verify()
            {
                calls++;
                Assert.AreNotSame(source, filter.sharedMesh);
                Assert.AreNotSame(source, second.sharedMesh);
                Assert.AreNotSame(second.sharedMesh, filter.sharedMesh);
                if (outcome == "exception") throw new InvalidOperationException("joint constraint");
                return outcome == "ok";
            }
            try
            {
                var instances = new[] { root, other };
                string ticket = Ticket(UnityScriptEdit.PreviewBatch(group, instances, null, Edit, Stretch, Verify));
                Assert.AreEqual(0, calls);
                if (outcome == "lateCollider") linked.sharedMesh = null;
                if (outcome == "stale") other.name += "2";
                string current = UnitySelectionStamp.Capture(group);
                if (outcome == "ok")
                {
                    Assert.AreEqual(2, UnityEditPreview.Apply(group, ticket));
                    Undo.PerformUndo();
                    Assert.AreEqual(before, UnitySelectionStamp.Capture(group));
                    Undo.PerformRedo();
                    Assert.AreEqual(1.2f, filter.sharedMesh.bounds.size.y, 1e-6);
                    Assert.AreEqual(1.2f, second.sharedMesh.bounds.size.y, 1e-6);
                    Undo.PerformUndo();
                }
                else Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(group, ticket));
                Assert.AreEqual(outcome == "stale" || outcome == "lateCollider" ? 0 : 1, calls);
                Assert.AreEqual(current, UnitySelectionStamp.Capture(group));
                Assert.AreSame(source, root.GetComponent<MeshCollider>().sharedMesh);
                Assert.AreSame(outcome == "lateCollider" ? null : source, linked.sharedMesh);
                Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(group, ticket));
            }
            finally
            {
                root.transform.SetParent(null);
                Object.DestroyImmediate(group);
            }
        }

        [Test]
        public void InvalidBatchFailsBeforeInvokingAnyScript()
        {
            int calls = 0;
            bool Trial(GameObject local) { calls++; return Edit(local); }
            var nested = Object.Instantiate(root, root.transform);
            foreach (var parts in new[] { new[] { root, root }, new[] { root, nested }, Array.Empty<GameObject>() })
                Assert.Throws<ArgumentException>(() => UnityScriptEdit.PreviewBatch(root, parts, null, Trial, Stretch));
            Assert.AreEqual(0, calls);
        }

        [Test]
        public void PriorUserUndoSurvivesARevertedScriptTrial()
        {
            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(root, "User rename");
            var before = root.name;
            root.name = "User choice";
            Mesh temporary = null;
            bool Native(GameObject go)
            {
                var f = go.GetComponent<MeshFilter>();
                temporary = Object.Instantiate(f.sharedMesh);
                Undo.IncrementCurrentGroup();
                Undo.RegisterCreatedObjectUndo(temporary, "Script copy");
                Undo.RegisterCompleteObjectUndo(f, "Script edit");
                f.sharedMesh = temporary;
                return Edit(go);
            }
            string ticket = Ticket(UnityScriptEdit.Preview(root, null, Native, Stretch));
            Assert.True(temporary == null);
            Assert.AreEqual("User choice", root.name);
            Undo.PerformUndo();
            Assert.AreEqual(before, root.name);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
        }

        [TestCase("trigger")]
        [TestCase("center")]
        [TestCase("size")]
        [TestCase("enabled")]
        [TestCase("type")]
        [TestCase("sphere")]
        [TestCase("capsule")]
        [TestCase("replacement")]
        public void AChangedCollisionVolumeInvalidatesTheTicket(string change)
        {
            var box = root.GetComponent<BoxCollider>();
            var sphere = root.AddComponent<SphereCollider>();
            var capsule = root.AddComponent<CapsuleCollider>();
            string ticket = Ticket(UnityScriptEdit.Preview(root, null, Edit, Stretch));
            switch (change)
            {
                case "trigger": box.isTrigger = true; break;
                case "center": box.center = .1f * Vector3.back; break;
                case "size": box.size = new Vector3(1.3f, 1, 1.3f); break;
                case "enabled": sphere.enabled = false; break;
                case "sphere": sphere.radius *= 2; break;
                case "capsule": capsule.direction = 2; break;
                case "replacement":
                    Object.DestroyImmediate(capsule);
                    root.AddComponent<CapsuleCollider>();
                    break;
                case "type":
                    Object.DestroyImmediate(sphere);
                    root.AddComponent<BoxCollider>();
                    break;
            }
            string revised = UnitySelectionStamp.Capture(root);
            Assert.Throws<InvalidOperationException>(() => UnityEditPreview.Apply(root, ticket));
            Assert.AreSame(source, filter.sharedMesh);
            Assert.AreEqual(revised, UnitySelectionStamp.Capture(root));
        }
    }
}
