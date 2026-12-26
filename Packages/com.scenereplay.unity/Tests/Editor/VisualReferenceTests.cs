using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class VisualReferenceTests
    {
        private GameObject root;
        [SetUp]
        public void Create()
        {
            root=GameObject.CreatePrimitive(PrimitiveType.Cube);
            root.transform.position=new Vector3(1,2,-1);
            root.transform.localScale=new Vector3(1,0.5f,0.75f);
        }

        [TearDown]
        public void Destroy()=>Object.DestroyImmediate(root);

        private JObject Capture()=>UnityVisualReference.Run(root,JObject.Parse("{'action':'capture'}"));

        private JObject Compare(JToken reference)=>UnityVisualReference.Run(root,new JObject {
            ["action"]="compare",["reference"]=reference,["review"]=true });

        private static string Mask(int w,int h,bool alpha)
        {
            var texture=new Texture2D(128,128,TextureFormat.RGBA32,false);
            try
            {
                var pixels=new Color32[128*128];
                for (int i=0;i<pixels.Length;i++)
                {
                    bool hit=Math.Abs(i%128-63.5f)<w/2 && Math.Abs(i/128-63.5f)<h/2;
                    pixels[i]=hit ? new Color32(0,0,0,255) : new Color32(255,255,255,(byte)(alpha ? 0 : 255));
                }
                texture.SetPixels32(pixels);
                return Convert.ToBase64String(texture.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(texture); }
        }

        [Test]
        public void CalibrationRetainsWorldTranslationAndProvidesDifferenceOverlay()
        {
            var capture=Capture();
            Assert.AreEqual(1,(float)capture["minIoU"]);
            Assert.AreEqual(4,capture["reference"]["views"].Count());
            var initial=Compare(capture["reference"]);
            Assert.AreEqual(1,(float)initial["score"]);
            var bounds=initial["constraints"];
            Assert.AreEqual(1,(float)bounds["size"][0],0.02);
            Assert.AreEqual(0.5f,(float)bounds["size"][1],0.02);
            Assert.AreEqual(-1,(float)bounds["center"][2],0.02);
            root.transform.position+=0.2f*Vector3.right;
            var changed=Compare(capture["reference"]);
            Assert.Less((float)changed["score"],0.95);
            Assert.AreEqual(1,(float)changed["views"]["right"]["iou"]);
            Assert.Less((float)changed["views"]["front"]["offsetPixels"][0],-10);
            Assert.Greater((int)changed["views"]["front"]["missingPixels"],0);
            Assert.Greater((int)changed["views"]["front"]["extraPixels"],0);
            Assert.AreEqual(137,Convert.FromBase64String((string)changed["review"]["diffBase64"])[0]);
            root.transform.position+=2*Vector3.right;
            Assert.IsTrue((bool)Compare(capture["reference"])["clipped"]);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ExternalPngMasksReconstructMetricConstraintsAcrossViews(bool alpha)
        {
            var views=new JObject { ["front"]=Mask(64,32,alpha),["top"]=Mask(64,48,alpha) };
            var reference=new JObject { ["center"]=new JArray(1,2,-1),["span"]=2,
                ["views"]=views,["foreground"]=alpha?"alpha":"dark" };
            var result=Compare(reference);
            Assert.AreEqual(1,(float)result["minIoU"],result["views"].ToString());
            Assert.AreEqual(0.75f,(float)result["constraints"]["size"][2],0.0001f);
            Assert.AreEqual(0,(float)result["constraints"]["maxDisagreementPixels"]);
            views["top"]=Mask(48,48,alpha);
            Assert.AreEqual(10,(float)Compare(reference)["constraints"]["maxDisagreementPixels"]);
        }

        [Test]
        public void RejectMalformedOrUnderdeterminedReference()
        {
            var reference=(JObject)Capture()["reference"];
            var views=(JObject)reference["views"];
            views.Remove("front");
            views.Remove("right");
            Assert.Throws<ArgumentException>(()=>Compare(reference));
            views["front"]="not PNG";
            Assert.Throws<ArgumentException>(()=>Compare(reference));
            views["front"]=Mask(128,128,true);
            Assert.Throws<ArgumentException>(()=>Compare(reference));
            views["front"]=views["top"];
            reference["span"]=0;
            Assert.Throws<ArgumentException>(()=>Compare(reference));
        }
    }
}
