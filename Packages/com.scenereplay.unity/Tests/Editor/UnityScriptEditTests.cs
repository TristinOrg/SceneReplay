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

        [TestCase("partial")]
        [TestCase("uv")]
        [TestCase("faces")]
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
    }
}
