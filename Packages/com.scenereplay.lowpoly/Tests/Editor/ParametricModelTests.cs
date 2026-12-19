using NUnit.Framework;
using SceneReplay.Unity;
using UnityEngine;

namespace SceneReplay.LowPoly.Tests
{
    public sealed class ParametricModelTests
    {
        [TestCase("house", 10, 9, 6)]
        [TestCase("bookshelf", 1.6f, 2, 0.4f)]
        [TestCase("table", 2, 0.8f, 1)]
        [TestCase("chair", 0.6f, 1, 0.5f)]
        public void SerializedDimensionsMatchGeneratedBounds(string kind, float w, float h, float d)
        {
            var serializer = new ShapeJsonSerializer();
            var shape = LowPolyParametricModels.Create(kind, w, h, d);
            string json = serializer.Serialize(shape);
            Assert.AreEqual(json, serializer.Serialize(LowPolyParametricModels.Create(kind, w, h, d)));
            var model = new LowPolyModelGenerator().Generate(serializer.DeserializeShape(json));
            try
            {
                var bounds = new Bounds(Vector3.zero, Vector3.zero);
                foreach (var renderer in model.GetComponentsInChildren<Renderer>()) bounds.Encapsulate(renderer.bounds);
                Assert.Less(Vector3.Distance(new Vector3(w, h, d), bounds.size), 0.0001f);
                Assert.AreEqual(0, bounds.min.y, 0.0001f);
                Assert.AreEqual(shape.Root.Children.Count+1, model.GetComponent<UnityShapeModel>().BindingCount);
            }
            finally { Object.DestroyImmediate(model); }
        }

        [Test]
        public void GridSpacingAndRangesAreValidated()
        {
            var shelf = LowPolyParametricModels.Create("bookshelf", rows: 3, bays: 4);
            Assert.AreEqual(21, shelf.Root.Children.Count);
            Assert.Throws<System.ArgumentException>(() => LowPolyParametricModels.Create("house", rows: 12));
            Assert.Throws<System.ArgumentException>(() => LowPolyParametricModels.Create("chair", float.NaN));
            Assert.Throws<System.ArgumentException>(() => LowPolyParametricModels.Create("table", bays: 2));
        }
    }
}
