using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class AgentContextTests
    {
        private GameObject root;

        [SetUp]
        public void SetUp()
        {
            ShapeNode group = new("house", "House", ShapeTypes.Group);
            for (int i = 0; i < 99; i++)
            {
                var part = new ShapeNode($"p{i}", "Tile-\u5c4b\u9876", ShapeTypes.Group);
                part.Appearance.ColorRole = i % 2 == 0 ? "red" : "blue";
                group.Add(part);
            }
            root = new UnityShapeModelGenerator(System.Array.Empty<IUnityShapeGenerator>()).Generate(new("House", group));
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root);

        [Test]
        public void UnicodePagesAreBoundedAndComplete()
        {
            var seen = new HashSet<string>();
            int? cursor = 0;
            while (cursor.HasValue)
            {
                string text = UnityAgentContext.Read(root, budget: 512, offset: cursor.Value);
                Assert.LessOrEqual(Encoding.UTF8.GetByteCount(text), 512);
                var page = JObject.Parse(text);
                foreach (var row in page["rows"]) Assert.IsTrue(seen.Add((string)row[0]));
                cursor = (int?)page["next"];
            }
            Assert.AreEqual(100, seen.Count);
        }

        [Test]
        public void CanFocusAndFilterBySemanticRole()
        {
            Assert.AreEqual(50, (int)JObject.Parse(UnityAgentContext.Read(root, filter: "RED"))["total"]);
            Assert.AreEqual(1, (int)JObject.Parse(UnityAgentContext.Read(root, focus: "p1"))["total"]);
            Assert.AreEqual(1, (int)JObject.Parse(UnityAgentContext.Read(root, depth: 0))["total"]);
            Assert.Throws<System.ArgumentException>(() => UnityAgentContext.Read(root, focus: "missing"));
            Assert.Throws<System.ArgumentException>(() => UnityAgentContext.Read(root, budget: 10));
        }

        [Test]
        public void CompactRowsReduceBytesForTheSameHundredBindings()
        {
            int full = Encoding.UTF8.GetByteCount(UnityModelInventory.Query(root, limit: 100));
            string context = UnityAgentContext.Read(root, budget: 65536);
            int compact = Encoding.UTF8.GetByteCount(context);
            Assert.AreEqual(100, ((JArray)JObject.Parse(context)["rows"]).Count);
            TestContext.WriteLine($"Context bytes: {full} full, {compact} compact");
            Assert.Less(compact * 2, full);
        }
    }
}
