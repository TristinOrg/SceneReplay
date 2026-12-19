using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    public static partial class UnityCharacterBuilder
    {
        private sealed partial class Character
        {
            internal void Outfit()
            {
                // Underlayer, waist and bloused jacket with a fitted utility belt.
                Loft(Layer.Trousers,Zone.Body,16,
                    Y(0.819f,0.127f,0.082f,0,-0.012f),Y(0.848f,0.167f,0.108f,0,-0.01f),
                    Y(0.91f,0.181f,0.119f,0,-0.008f),Y(0.974f,0.164f,0.106f),
                    Y(1.028f,0.145f,0.093f));
                Loft(Layer.Straps,Zone.Body,16,Y(0.955f,0.174f,0.115f),Y(1.002f,0.167f,0.11f));
                Loft(Layer.Metal,Zone.Body,8,Y(0.962f,0.034f,0.009f,0,0.113f),Y(0.997f,0.034f,0.009f,0,0.113f));
                Loft(Layer.Boots,Zone.Body,8,Y(0.968f,0.023f,0.006f,0,0.12f),Y(0.991f,0.023f,0.006f,0,0.12f));
                Loft(Layer.Lining,Zone.Body,16,Y(0.998f,0.164f,0.106f),Y(1.044f,0.168f,0.11f));
                Loft(Layer.Jacket,Zone.Body,16,
                    Y(1.027f,0.169f,0.112f),Y(1.07f,0.18f,0.124f),Y(1.112f,0.166f,0.112f),
                    Y(1.17f,0.16f,0.11f),Y(1.245f,0.184f,0.128f,0,0.007f),
                    Y(1.319f,0.205f,0.134f,0,0.01f),Y(1.383f,0.211f,0.114f,0,0.004f),
                    Y(1.424f,0.201f,0.098f),Y(1.459f,0.125f,0.082f),Y(1.47f,0.075f,0.066f));
                // Center zipper follows the front meridian rather than crossing through the chest.
                var zip=new Vector3[] { new(0,1.007f,0.111f),new(0,1.07f,0.125f),new(0,1.112f,0.113f),
                    new(0,1.17f,0.111f),new(0,1.245f,0.136f),new(0,1.319f,0.145f),new(0,1.383f,0.119f),
                    new(0,1.424f,0.10f),new(0,1.46f,0.085f) };
                for (int i=1;i<zip.Length;i++) Bar(Layer.Lining,Zone.Body,zip[i-1],zip[i],0.007f);
                Bar(Layer.Metal,Zone.Body,new Vector3(0,1.341f,0.145f),new Vector3(0,1.375f,0.13f),0.008f);
                // Ribbed collar, bandana and knot.
                Loft(Layer.Lining,Zone.Body,14,Y(1.402f,0.12f,0.105f),Y(1.459f,0.123f,0.109f));
                Loft(Layer.Trim,Zone.Neck,14,Y(1.427f,0.094f,0.117f,0,0.004f),
                    Y(1.469f,0.112f,0.105f),Y(1.491f,0.097f,0.091f));
                Bar(Layer.Trim,Zone.Neck,new Vector3(0.066f,1.457f,0.076f),new Vector3(0.137f,1.405f,0.086f),0.022f,0.009f);
                // Compact back pack with reflective patch and a single hip pouch.
                Loft(Layer.Boots,Zone.Body,10,Y(1.11f,0.106f,0.045f,0,-0.142f),
                    Y(1.153f,0.139f,0.071f,0,-0.142f),Y(1.361f,0.138f,0.071f,0,-0.142f),
                    Y(1.413f,0.096f,0.048f,0,-0.134f));
                Loft(Layer.Lining,Zone.Body,10,Y(1.184f,0.117f,0.041f,0,-0.193f),
                    Y(1.32f,0.118f,0.043f,0,-0.193f),Y(1.34f,0.092f,0.03f,0,-0.193f));
                Bar(Layer.Trim,Zone.Body,new Vector3(-0.071f,1.275f,-0.227f),new Vector3(0.071f,1.275f,-0.227f),0.012f);
                Loft(Layer.Boots,Zone.Body,8,Y(0.871f,0.058f,0.034f,-0.148f,0.076f),
                    Y(0.891f,0.068f,0.04f,-0.148f,0.076f),Y(0.981f,0.065f,0.04f,-0.148f,0.076f));
                Loft(Layer.Trim,Zone.Body,8,Y(0.929f,0.068f,0.042f,-0.148f,0.077f),
                    Y(0.955f,0.068f,0.042f,-0.148f,0.077f));
                foreach (int s in new[] {-1,1})
                {
                    // Shoulder webbing wraps from the back panel onto the front yoke.
                    var band=new Vector3[] { new(s*0.1f,1.325f,-0.154f),new(s*0.129f,1.461f,-0.062f),
                        new(s*0.123f,1.457f,0.056f),new(s*0.122f,1.34f,0.116f),
                        new(s*0.12f,1.271f,0.109f),new(s*0.155f,1.137f,0.036f) };
                    for (int i=1;i<band.Length;i++) Bar(Layer.Straps,Zone.Body,band[i-1],band[i],0.016f);
                    Bar(Layer.Metal,Zone.Body,new Vector3(s*0.121f,1.284f,0.112f),new Vector3(s*0.122f,1.308f,0.116f),0.018f);
                    Bar(Layer.Lining,Zone.Body,new Vector3(s*0.057f,1.093f,0.112f),new Vector3(s*0.097f,1.161f,0.09f),0.006f);
                    Sleeve(s);
                    Leg(s);
                }
            }

            private void Sleeve(int s)
            {
                const float y=1.406f;
                Ring A(float x,float h,float d,float z=0) => Arm(s,x,y,z,h,d);
                Loft(Layer.Jacket,Zone.Arm,12,A(0.123f,0.067f,0.078f),A(0.167f,0.077f,0.095f),
                    A(0.205f,0.078f,0.09f),A(0.245f,0.073f,0.079f),A(0.356f,0.063f,0.071f,-0.005f),
                    A(0.419f,0.059f,0.062f,-0.009f),A(0.467f,0.056f,0.058f,-0.012f),
                    A(0.489f,0.054f,0.056f,-0.012f),A(0.523f,0.057f,0.06f,-0.01f),
                    A(0.57f,0.056f,0.058f,-0.006f),A(0.672f,0.045f,0.049f),A(0.688f,0.043f,0.046f));
                Loft(Layer.Lining,Zone.Arm,12,A(0.165f,0.079f,0.096f),A(0.208f,0.082f,0.094f),A(0.261f,0.075f,0.082f));
                Loft(Layer.Trim,Zone.Arm,12,A(0.261f,0.075f,0.082f),A(0.292f,0.074f,0.081f));
                Loft(Layer.Lining,Zone.Arm,12,A(0.673f,0.047f,0.049f),A(0.71f,0.038f,0.042f));
                Loft(Layer.Trim,Zone.Arm,12,A(0.65f,0.05f,0.053f),A(0.662f,0.049f,0.052f));
                Loft(Layer.Skin,Zone.Arm,10,A(0.697f,0.032f,0.036f),A(0.724f,0.026f,0.035f),
                    A(0.748f,0.024f,0.042f),A(0.787f,0.021f,0.045f),A(0.813f,0.015f,0.04f));
                float[] tips={0.856f,0.875f,0.883f,0.877f};
                for (int i=0;i<4;i++)
                {
                    float z=(i-1.5f)*0.0205f;
                    float end=tips[i];
                    Loft(Layer.Skin,Zone.Arm,8,Arm(s,0.796f,y,z,0.012f,0.0104f),
                        Arm(s,end-0.032f,y-0.002f,z,0.011f,0.0096f),
                        Arm(s,end-0.006f,y-0.008f,z*1.07f,0.008f,0.008f),
                        Arm(s,end,y-0.011f,z*1.07f,0.005f,0.005f));
                }
                Bar(Layer.Skin,Zone.Arm,new Vector3(s*0.748f,y-0.004f,0.024f),
                    new Vector3(s*0.778f,y-0.014f,0.061f),0.017f,0.013f);
                Bar(Layer.Skin,Zone.Arm,new Vector3(s*0.774f,y-0.014f,0.057f),
                    new Vector3(s*0.806f,y-0.022f,0.071f),0.014f,0.009f);
            }

            private void Leg(int s)
            {
                Ring L(float y,float width,float depth,float z=0,float x=0.102f) => Y(y,width,depth,x*s,z);
                Loft(Layer.Trousers,Zone.Leg,12,L(0.185f,0.053f,0.065f),L(0.24f,0.056f,0.066f),
                    L(0.347f,0.069f,0.079f,-0.01f),L(0.423f,0.066f,0.073f),
                    L(0.46f,0.063f,0.069f,0.012f),L(0.506f,0.067f,0.074f,0.02f),
                    L(0.555f,0.07f,0.08f,0.013f),L(0.677f,0.085f,0.093f,0.005f,0.098f),
                    L(0.788f,0.092f,0.1f,0,0.089f),L(0.844f,0.092f,0.107f,-0.005f,0.084f),
                    L(0.894f,0.091f,0.109f,-0.009f,0.079f),L(0.94f,0.079f,0.09f,-0.006f,0.078f));
                Loft(Layer.Boots,Zone.Leg,10,L(0.44f,0.045f,0.013f,0.065f),
                    L(0.497f,0.062f,0.028f,0.078f),L(0.546f,0.049f,0.017f,0.082f));
                Loft(Layer.Lining,Zone.Leg,10,L(0.609f,0.041f,0.07f,0,0.166f),
                    L(0.736f,0.038f,0.076f,0,0.168f));
                Loft(Layer.Straps,Zone.Leg,10,L(0.713f,0.042f,0.078f,0,0.169f),L(0.749f,0.039f,0.078f,0,0.169f));
                Loft(Layer.Sole,Zone.Leg,12,L(0,0.066f,0.132f,0.055f),L(0.015f,0.073f,0.14f,0.055f),
                    L(0.041f,0.074f,0.14f,0.055f));
                Loft(Layer.Boots,Zone.Leg,12,L(0.034f,0.074f,0.141f,0.055f),L(0.068f,0.073f,0.136f,0.053f),
                    L(0.096f,0.069f,0.111f,0.031f),L(0.122f,0.063f,0.084f,0.008f),
                    L(0.167f,0.068f,0.08f),L(0.223f,0.067f,0.078f));
                Loft(Layer.Trim,Zone.Leg,12,L(0.197f,0.069f,0.082f),L(0.213f,0.069f,0.081f));
                for (int j=0;j<3;j++)
                {
                    float y=0.09f+j*0.012f, z=0.135f-j*0.019f;
                    Bar(Layer.Metal,Zone.Leg,new Vector3(s*0.102f-0.036f,y,z),
                        new Vector3(s*0.102f+0.036f,y,z),0.004f);
                }
            }
        }
    }
}
