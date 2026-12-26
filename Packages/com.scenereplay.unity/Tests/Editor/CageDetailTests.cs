using System;
using NUnit.Framework;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CageDetailTests
    {
        [Test]
        public void ResizingDepthKeepsThinLateralDetailAndChecksOrientation()
        {
            var root=new GameObject("Trim");
            var template=new Mesh { vertices=new[]{new Vector3(1,0,-1),new Vector3(1,0,1),new Vector3(1,0,0),Vector3.zero},
                triangles=new[]{0,1,3,1,2,3} };
            var original=Object.Instantiate(template);
            var target=Object.Instantiate(template);
            Mesh deformed=null;
            try
            {
                var samples=original.vertices;
                samples[2].x-=0.000001f;
                original.vertices=samples;
                original.triangles=new[]{0,1,2};
                var binding=root.AddComponent<UnitySurfaceBinding>();
                binding.Initialize(template,new[]{0,1,2,3},"lowpoly/profile-cage");
                binding.PreserveCageDetail(template,samples);
                Assert.Throws<ArgumentException>(()=>binding.PreserveCageDetail(template,samples));
                var next=target.vertices;
                next[0].z=-1.01f;
                next[1].z=1.01f;
                target.vertices=next;
                binding.Validate(original,target,"lowpoly/profile-cage");
                deformed=binding.Deform(original,target);
                Assert.AreEqual(samples[2],deformed.vertices[2]);
                Assert.AreEqual(next[0],deformed.vertices[0]);
                next[2].x+=0.1f;
                target.vertices=next;
                Assert.Throws<InvalidOperationException>(()=>binding.Validate(original,target,"lowpoly/profile-cage"));
            }
            finally
            {
                if (deformed!=null) Object.DestroyImmediate(deformed);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(template);
                Object.DestroyImmediate(target);
            }
        }
    }
}
