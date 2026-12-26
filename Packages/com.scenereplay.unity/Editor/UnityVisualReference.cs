using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Calibrated world-space silhouettes. Mask rows follow Unity's bottom-up texture convention.</summary>
    public static class UnityVisualReference
    {
        internal const int Size=160;
        private const int Area=Size*Size;
        private static readonly string[] Names={"iso","front","top","right"};
        private static readonly byte[] Signature={137,80,78,71,13,10,26,10};
        private static readonly int[] Horizontal={-1,0,0,2}, Vertical={-1,1,2,1};

        internal static float Number(JToken value,float min,float max)
        {
            if (value?.Type is not (JTokenType.Float or JTokenType.Integer) ||
                !float.IsFinite((float)value) || (float)value<min || (float)value>max)
                throw new ArgumentException($"shape.vision.range: expected a finite number in [{min},{max}].");
            return (float)value;
        }

        internal static void Fields(JObject doc,params string[] names)
        {
            if (doc==null || doc.Properties().Any(p=>!names.Contains(p.Name)) ||
                doc["review"]!=null && doc["review"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.vision.request: unexpected fields or review type.");
        }

        private static string Encode(Color32[] pixels,int size)
        {
            var texture=new Texture2D(size,size,TextureFormat.RGBA32,false);
            try
            {
                texture.SetPixels32(pixels);
                return Convert.ToBase64String(texture.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(texture); }
        }

        private static bool[] Decode(JToken token,string foreground)
        {
            if (token?.Type!=JTokenType.String || ((string)token).Length>480000)
                throw new ArgumentException("shape.vision.png: use a base64 PNG.");
            byte[] bytes;
            try { bytes=Convert.FromBase64String((string)token); }
            catch (FormatException) { throw new ArgumentException("shape.vision.png: invalid base64."); }
            int Read(int at)=>(bytes[at]<<24)|(bytes[at+1]<<16)|(bytes[at+2]<<8)|bytes[at+3];
            if (bytes.Length<33 || !bytes.Take(8).SequenceEqual(Signature) || Read(8)!=13 ||
                Read(12)!=0x49484452 || Read(16)!=Read(20) || Read(16)<64 || Read(16)>1024)
                throw new ArgumentException("shape.vision.png: supply square 64 to 1024 px PNG masks.");
            int n=Read(16);
            var texture=new Texture2D(2,2,TextureFormat.RGBA32,false);
            try
            {
                if (!texture.LoadImage(bytes) || texture.width!=n || texture.height!=n)
                    throw new ArgumentException("shape.vision.png: invalid image.");
                var pixels=texture.GetPixels32();
                bool alpha=foreground=="alpha" || foreground=="auto" && pixels.Any(p=>p.a<128);
                var mask=new bool[Area];
                int Sample(int i)=>(2*i+1)*n/(2*Size);
                for (int i=0;i<Area;i++)
                {
                    var p=pixels[Sample(i%Size)+n*Sample(i/Size)];
                    bool light=299*p.r+587*p.g+114*p.b>=128000;
                    mask[i]=p.a>=128 && (alpha || light!=(foreground=="dark"));
                }
                CheckMask(mask);
                return mask;
            }
            finally { Object.DestroyImmediate(texture); }
        }

        private static void CheckMask(bool[] mask)
        {
            if (mask.Count(v=>v)<8)
                throw new ArgumentException("shape.vision.empty: use masks with at least eight foreground samples.");
            for (int i=0;i<Size;i++)
                if (mask[i] || mask[Area-Size+i] || mask[i*Size] || mask[i*Size+Size-1])
                    throw new ArgumentException("shape.vision.border: keep a background margin around each view.");
        }

        internal sealed class Target
        {
            internal readonly Vector3 Center;
            internal readonly float Span;
            internal readonly bool[][] Masks=new bool[Names.Length][];
            internal readonly JObject Constraints;

            internal Target(JObject doc)
            {
                Fields(doc,"center","span","views","foreground");
                if (doc["center"] is not JArray xyz || xyz.Count!=3 || doc["views"] is not JObject views ||
                    views.Properties().Count(p=>Names.Skip(1).Contains(p.Name))<2)
                    throw new ArgumentException("shape.vision.views: supply a world center and at least two of front, top, right.");
                Fields(views,Names);
                string fg=(string)doc["foreground"]??"auto";
                if (fg is not ("auto" or "white" or "dark" or "alpha"))
                    throw new ArgumentException("shape.vision.foreground: use auto, white, dark or alpha.");
                float Axis(int i)=>Number(xyz[i],-1000000,1000000);
                Center=new Vector3(Axis(0),Axis(1),Axis(2));
                Span=Number(doc["span"],0.0001f,1000000);
                for (int k=0;k<Names.Length;k++)
                    if (views[Names[k]]!=null) Masks[k]=Decode(views[Names[k]],fg);
                Constraints=Reconstruct(Masks);
            }

            // Orthographic extrema provide two independent observations of each axis with all three views.
            private JObject Reconstruct(bool[][] masks)
            {
                var sum=Vector3.zero;
                var count=Vector3.zero;
                var lengths=Vector3.zero;
                var firstMin=Vector3.zero;
                var firstMax=Vector3.zero;
                float mismatch=0;
                void Add(int axis,int left,int right)
                {
                    if (count[axis]>0)
                        mismatch=Mathf.Max(mismatch,Mathf.Abs(firstMin[axis]-left),Mathf.Abs(firstMax[axis]-right));
                    firstMin[axis]=left;
                    firstMax[axis]=right;
                    sum[axis]+=(left+right+1-Size)*0.5f;
                    lengths[axis]+=right-left+1;
                    count[axis]++;
                }
                for (int k=1;k<Names.Length;k++)
                {
                    if (masks[k]==null) continue;
                    var rect=Box(masks[k]);
                    Add(Horizontal[k],rect.xMin,rect.xMax-1);
                    Add(Vertical[k],rect.yMin,rect.yMax-1);
                }
                for (int i=0;i<3;i++)
                {
                    sum[i]=Center[i]+sum[i]*Span/(Size*count[i]);
                    lengths[i]*=Span/(Size*count[i]);
                }
                return new JObject { ["center"]=Vec(sum),["size"]=Vec(lengths),["observations"]=Vec(count),
                    ["worldUnitsPerPixel"]=Span/Size,["maxDisagreementPixels"]=mismatch };
            }

            internal Evaluation Evaluate(UnityReviewRender render)=>Score(render,render.Calibrated(Center,Span));

            // Re-use the measured projection only for another subset of views in the same camera frame.
            internal Evaluation Rescore(Evaluation observed,Target frame)
            {
                if (!Center.Equals(frame.Center) || Span!=frame.Span)
                    throw new ArgumentException("shape.vision.frame: calibration changed.");
                return Score(observed.Render,observed.Masks);
            }

            private Evaluation Score(UnityReviewRender render,bool[][] masks)
            {
                var byView=new JObject();
                var scores=new float[4];
                int active=0;
                float total=0,minimum=1;
                bool clipped=false;
                for (int k=0;k<Names.Length;k++)
                {
                    if (Masks[k]==null) continue;
                    active++;
                    int overlap=0,extra=0,missing=0;
                    for (int i=0;i<Area;i++)
                    {
                        if (masks[k][i])
                        {
                            if (Masks[k][i]) overlap++;
                            else extra++;
                        }
                        else if (Masks[k][i]) missing++;
                    }
                    float score=(float)overlap/(overlap+extra+missing);
                    total+=score;
                    minimum=Mathf.Min(minimum,score);
                    scores[k]=score;
                    clipped|=render.Clipped[k];
                    var expected=Box(Masks[k]);
                    var visible=Box(masks[k]);
                    byView[Names[k]]=new JObject { ["iou"]=score,["missingPixels"]=missing,["extraPixels"]=extra,
                        ["clipped"]=render.Clipped[k],["targetBox"]=Rect(expected),["observedBox"]=Rect(visible),
                        ["offsetPixels"]=new JArray(expected.center.x-visible.center.x,expected.center.y-visible.center.y) };
                }
                float mean=total/active;
                var report=new JObject { ["meanIoU"]=mean,["minIoU"]=minimum,["score"]=0.7f*mean+0.3f*minimum,
                    ["clipped"]=clipped,["views"]=byView,["constraints"]=Constraints,["resolution"]=Size };
                return new Evaluation(report,scores,render,masks);
            }

            internal JObject Review(Evaluation value)
            {
                var diff=new Color32[4*Area];
                for (int k=0;k<4;k++)
                for (int i=0;i<Area;i++)
                {
                    int x=i%Size+Size*(k%2), y=i/Size+Size*(1-k/2);
                    bool actual=value.Masks[k][i];
                    diff[x+2*Size*y]=Masks[k]==null ? new Color32(48,55,65,255) :
                        Masks[k][i] ? actual ? new Color32(169,182,193,255) : new Color32(46,126,216,255) :
                        actual ? new Color32(228,80,55,255) : new Color32(243,246,248,255);
                }
                return new JObject { ["imageBase64"]=Convert.ToBase64String(value.Render.Png()),
                    ["diffBase64"]=Encode(diff,2*Size),["mimeType"]="image/png",["views"]=new JArray(Names),
                    ["legend"]="blue missing, red excess, gray overlap, dark unused" };
            }
        }

        private static RectInt Box(bool[] mask)
        {
            int x0=Size,x1=-1,y0=Size,y1=-1;
            for (int i=0;i<Area;i++)
            {
                if (!mask[i]) continue;
                int x=i%Size,y=i/Size;
                x0=Math.Min(x,x0); x1=Math.Max(x,x1); y0=Math.Min(y,y0); y1=Math.Max(y,y1);
            }
            return x1<0 ? new RectInt() : new RectInt(x0,y0,x1-x0+1,y1-y0+1);
        }

        internal sealed class Evaluation
        {
            internal readonly JObject Report;
            internal readonly float[] IoU;
            internal readonly UnityReviewRender Render;
            internal readonly bool[][] Masks;
            internal float Score=>(float)Report["score"];
            internal Evaluation(JObject report,float[] scores,UnityReviewRender render,bool[][] masks)
            {
                Report=report;
                IoU=scores;
                Render=render;
                Masks=masks;
            }
        }

        private static JArray Rect(RectInt r)=>new(r.x,r.y,r.width,r.height);
        internal static JArray Vec(Vector3 p)=>new(p.x,p.y,p.z);

        public static JObject Run(GameObject root,JObject request)
        {
            UnityModelEdit.RequireScene(root);
            bool capture=(string)request?["action"]=="capture";
            if (capture) Fields(request,"mode","action","review");
            else
            {
                Fields(request,"mode","action","reference","review");
                if ((string)request["action"]!="compare")
                    throw new ArgumentException("shape.vision.action: expected capture or compare.");
            }
            var render=new UnityReviewRender(root,Size,true);
            JObject reference;
            if (capture)
            {
                var bounds=render.SceneBounds;
                float span=2.6f*bounds.extents.magnitude;
                var masks=render.Calibrated(bounds.center,span);
                var views=new JObject();
                for (int k=0;k<Names.Length;k++)
                {
                    CheckMask(masks[k]);
                    views[Names[k]]=Encode(masks[k].Select(hit=>hit ? new Color32(255,255,255,255) :
                        new Color32(0,0,0,255)).ToArray(),Size);
                }
                reference=new JObject { ["center"]=Vec(bounds.center),["span"]=span,["views"]=views };
                render=new UnityReviewRender(root,Size,true);
            }
            else reference=request["reference"] as JObject;
            var target=new Target(reference);
            var result=target.Evaluate(render);
            if (capture) result.Report["reference"]=reference;
            if ((bool?)request["review"]==true) result.Report["review"]=target.Review(result);
            return result.Report;
        }
    }
}
