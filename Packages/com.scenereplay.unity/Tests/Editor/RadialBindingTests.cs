using System;
using NUnit.Framework;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class RadialBindingTests
    {
        private Mesh control,source,projected;
        private GameObject root;
        private UnitySurfaceBinding binding;
        private const string Lathe="lowpoly/lathe-profile";

        [SetUp]
        public void Setup()
        {
            root=new GameObject("Radial test");
            binding=root.AddComponent<UnitySurfaceBinding>();
            control=new Mesh { vertices=new[]{Vector3.right,Vector3.right+Vector3.up} };
            source=new Mesh { vertices=new[]{new Vector3(0.8f,0.02f,0.6f), new Vector3(0.1f,0,0),
                new Vector3(0.8f,1.02f,0.6f)}, triangles=new[]{0,1,2} };
            binding.InitializeRadial(control,new[]{0,0,1},source.vertices,2);
        }

        [TearDown]
        public void Cleanup()
        {
            foreach(var obj in new Object[]{root,source,control,projected}) if (obj!=null) Object.DestroyImmediate(obj);
        }

        [Test]
        public void NonLatticeSamplesAndCapInteriorSurviveSerializationAndProjectBounds()
        {
            var saved=JsonUtility.ToJson(binding);
            binding.Initialize(control,new[]{0,0,1},Lathe);
            Assert.IsFalse(binding.UsesRadialSamples);
            JsonUtility.FromJsonOverwrite(saved,binding);
            control.vertices=new[]{new Vector3(1.25f,0.1f,0),new Vector3(1,1,0)};
            binding.Validate(source,control,Lathe);
            projected=binding.Deform(source,control);
            Assert.Less(Vector3.Distance(new Vector3(1,0.12f,0.75f),projected.vertices[0]),1e-6f);
            Assert.AreEqual(0.125f,projected.vertices[1].x,1e-6f);
            Assert.AreEqual(source.vertices[2],projected.vertices[2]);
            var bounds=binding.ProjectedBounds(control);
            Assert.Less((projected.bounds.min-bounds.min).magnitude,1e-6f);
            Assert.Less((projected.bounds.max-bounds.max).magnitude,1e-6f);
            CollectionAssert.AreEqual(source.triangles,projected.triangles);
        }

        [Test]
        public void RejectsReversedStripsAndChangedControlCount()
        {
            Assert.Throws<InvalidOperationException>(()=>binding.ValidateProfile(3,true));
            Assert.Throws<InvalidOperationException>(()=>binding.ValidateProfile(2,false));
            control.vertices=new[]{new Vector3(1,2,0),new Vector3(1,1,0)};
            Assert.Throws<InvalidOperationException>(()=>binding.Validate(source,control,Lathe));
        }
    }
}
