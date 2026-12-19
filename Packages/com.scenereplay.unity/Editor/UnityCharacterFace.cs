using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    public static partial class UnityCharacterBuilder
    {
        private sealed partial class Character
        {
            internal void Portrait()
            {
                Loft(Layer.Skin,Zone.Neck,12,Y(1.42f,0.069f,0.061f),Y(1.46f,0.061f,0.056f),
                    Y(1.505f,0.052f,0.054f),Y(1.55f,0.06f,0.061f));
                Loft(Layer.Face,Zone.Head,20,
                    Y(1.506f,0.025f,0.035f,0,0.041f),Y(1.521f,0.058f,0.063f,0,0.021f),
                    Y(1.549f,0.08f,0.081f,0,0.012f),Y(1.58f,0.095f,0.094f,0,0.005f),
                    Y(1.612f,0.098f,0.096f,0,0.002f),Y(1.651f,0.099f,0.1f),
                    Y(1.695f,0.09f,0.092f),Y(1.731f,0.057f,0.059f));
                // Nose bridge and tip.
                Loft(Layer.Face,Zone.Head,8,Y(1.567f,0.009f,0.007f,0,0.099f),
                    Y(1.574f,0.014f,0.011f,0,0.106f),Y(1.582f,0.01f,0.013f,0,0.105f),
                    Y(1.611f,0.006f,0.005f,0,0.095f));
                foreach (int s in new[] {-1,1})
                {
                    Oval(Layer.Face,Zone.Head,new Vector3(s*0.098f,1.59f,0),new Vector3(0.016f,0.026f,0.017f));
                    Oval(Layer.Trim,Zone.Head,new Vector3(s*0.106f,1.568f,0.007f),new Vector3(0.007f,0.008f,0.008f),8);
                    Eye(s);
                }
                Lips();
                // Swept fringe over an asymmetric cropped bob with copper highlight planes.
                Loft(Layer.Hair,Zone.Head,18,Y(1.524f,0.072f,0.046f,0,-0.055f),
                    Y(1.565f,0.096f,0.071f,0,-0.049f),Y(1.619f,0.11f,0.087f,0,-0.032f),
                    Y(1.666f,0.114f,0.109f,0,-0.01f),Y(1.705f,0.106f,0.113f,-0.004f,-0.004f),
                    Y(1.746f,0.078f,0.077f,-0.016f,-0.008f),Y(1.76f,0.033f,0.035f,-0.022f,-0.007f));
                Loft(Layer.Hair,Zone.Head,10,Y(1.6f,0.004f,0.009f,-0.091f,0.064f),
                    Y(1.645f,0.024f,0.023f,-0.083f,0.069f),Y(1.687f,0.071f,0.042f,-0.042f,0.074f),
                    Y(1.72f,0.073f,0.039f,-0.009f,0.06f),Y(1.745f,0.035f,0.024f,0,0.035f));
                Loft(Layer.Locks,Zone.Head,8,Y(1.641f,0.005f,0.007f,-0.068f,0.089f),
                    Y(1.683f,0.037f,0.019f,-0.024f,0.099f),Y(1.714f,0.039f,0.023f,0.01f,0.082f),
                    Y(1.735f,0.026f,0.018f,0.014f,0.052f));
                Loft(Layer.Hair,Zone.Head,10,Y(1.592f,0.006f,0.011f,0.096f,0.041f),
                    Y(1.654f,0.021f,0.039f,0.088f,0.046f),Y(1.691f,0.042f,0.04f,0.066f,0.051f),
                    Y(1.726f,0.036f,0.025f,0.037f,0.052f));
                for (int i=0;i<2;i++)
                {
                    float y=1.655f+i*0.012f;
                    Bar(Layer.Trim,Zone.Head,new Vector3(0.077f,y,0.085f),new Vector3(0.101f,y+0.008f,0.058f),0.003f);
                }
            }

            private void Eye(int s)
            {
                const float y=1.607f;
                float x=s*0.038f;
                float Depth(float px) => 0.098f-5.5f*px*px;
                // Conform each eye layer to the curved cheek rather than a flat image plane.
                void Lens(Layer layer,float cx,float cy,float d,float w,float h,float thickness)
                {
                    var mesh=Get(layer);
                    int first=mesh.Points.Count;
                    Oval(layer,Zone.Head,new Vector3(cx,cy,d),new Vector3(w,h,thickness),12);
                    for (int i=first;i<mesh.Points.Count;i++)
                    {
                        var v=mesh.Points[i];
                        float px=v.x/(scale*(1+(build-1)*0.14f));
                        v.z+=Depth(px)*scale*(1+(build-1)*0.12f);
                        mesh.Points[i]=v;
                    }
                }
                Lens(Layer.Sclera,x,y,0,0.021f,0.012f,0.007f);
                Lens(Layer.Eyes,x,y,0.0068f,0.0105f,0.011f,0.003f);
                Lens(Layer.Ink,x,y,0.009f,0.0061f,0.008f,0.002f);
                Lens(Layer.Sclera,x-0.0032f,y+0.0035f,0.011f,0.0023f,0.0023f,0.001f);
                var browA=new Vector3(s*0.016f,y+0.022f,Depth(0.016f)+0.002f);
                var browB=new Vector3(s*0.045f,y+0.029f,Depth(0.045f)+0.005f);
                var browC=new Vector3(s*0.066f,y+0.023f,Depth(0.066f)+0.002f);
                Bar(Layer.Hair,Zone.Head,browA,browB,0.0044f,0.004f);
                Bar(Layer.Hair,Zone.Head,browB,browC,0.004f,0.0012f);

                // Eyelids slide over the iris. The crease remains attached to the face.
                var skin=Get(Layer.Face);
                foreach (int sign in new[] {-1,1})
                {
                    for (int i=0;i<=12;i++)
                    {
                        float u=i/6f-1, px=x+0.023f*u;
                        float curve=Mathf.Sqrt(Mathf.Max(0,1-u*u));
                        float seam=y-0.001f*curve;
                        var rim=new Vector3(px,seam+sign*(0.012f*curve+0.001f),Depth(px)+0.0145f*curve);
                        var basePoint=new Vector3(px,y+sign*(0.018f*curve+0.003f),Depth(px)-0.002f);
                        int a=Vertex(skin,Zone.Head,sign>0?rim:basePoint,i/12f,0);
                        int b=Vertex(skin,Zone.Head,sign>0?basePoint:rim,i/12f,1);
                        Animate(skin,"Blink",sign>0?a:b,new Vector3(px,seam,Depth(px)+0.016f*curve));
                        if (i==0) continue;
                        Tri(skin,a-2,a,b);
                        Tri(skin,a-2,b,b-2);
                    }
                }
            }

            private void Lips()
            {
                var lips=Get(Layer.Mouth);
                for (int i=0;i<=16;i++)
                {
                    float t=i/8f-1, corner=t*t;
                    for (int j=0;j<2;j++)
                    {
                        float h=(j==0?-0.0038f:0.0029f)*(1.1f-corner);
                        var p=new Vector3(t*0.023f,1.548f+h+0.0015f*corner,0.095f-0.0039f*corner);
                        int a=Vertex(lips,Zone.Head,p,0.5f+0.5f*t,j);
                        Animate(lips,"Smile",a,new Vector3(t*0.029f,p.y+0.009f*corner,p.z-0.0003f*corner));
                        if (i>0 && j==1)
                        {
                            Tri(lips,a-3,a-1,a);
                            Tri(lips,a-3,a,a-2);
                        }
                    }
                }
            }
        }
    }
}
