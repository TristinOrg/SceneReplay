using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Build an original, posed courier in a local +Z-forward frame. No project assets are created.</summary>
    public static partial class UnityCharacterBuilder
    {
        private static readonly Dictionary<GameObject,List<Object>> Owned = new();

        public static GameObject Create(JObject options)
        {
            options ??= new JObject();
            var allowed=new[] {"height","build","jacketColor","trouserColor","skinColor","hairColor","accentColor"};
            if (options.Properties().Any(p=>!allowed.Contains(p.Name)))
                throw new ArgumentException("Unsupported character option.");
            float Read(string key,float fallback,float min,float max)
            {
                if (options[key]==null) return fallback;
                var token=options[key];
                if (token.Type is not (JTokenType.Float or JTokenType.Integer) || !float.IsFinite((float)token) ||
                    (float)token<min || (float)token>max)
                    throw new ArgumentException($"Use {key} in [{min},{max}].");
                return (float)token;
            }
            float height=Read("height",1.76f,1.4f,2.2f);
            float build=Read("build",1f,0.75f,1.4f);
            var root=new GameObject("Kestrel Courier");
            var owned=new List<Object>();
            Owned.Add(root,owned);
            try
            {
                var artist=new Character(root,owned,height,build,options);
                artist.Rig();
                artist.Outfit();
                artist.Portrait();
                artist.Finish();
                return root;
            }
            catch
            {
                Dispose(root);
                throw;
            }
        }

        /// <summary>Release only transient objects allocated by this builder, leaving saved assets intact.</summary>
        public static void Dispose(GameObject root)
        {
            if (ReferenceEquals(root,null) || !Owned.TryGetValue(root,out var resources)) return;
            Owned.Remove(root);
            if (root!=null && !EditorUtility.IsPersistent(root)) Object.DestroyImmediate(root);
            foreach (var resource in resources)
                if (resource!=null && !EditorUtility.IsPersistent(resource)) Object.DestroyImmediate(resource);
        }

        private sealed partial class Character
        {
            private enum Zone { Body, Neck, Arm, Leg, Head }
            private enum Layer
            {
                Jacket, Trousers, Trim, Lining, Boots, Sole, Metal, Straps,
                Skin, Face, Eyes, Ink, Mouth, Hair, Locks, Sclera
            }
            private sealed class Batch
            {
                internal readonly List<Vector3> Points=new();
                internal readonly List<int> Triangles=new();
                internal readonly List<Vector2> UV=new();
                internal readonly List<BoneWeight> Weights=new();
                internal readonly Dictionary<string,Dictionary<int,Vector3>> Expressions=new();
            }

            private readonly GameObject root;
            private readonly List<Object> owned;
            private readonly List<Transform> bones=new();
            private readonly Dictionary<Bone,int> indices=new();
            private readonly Dictionary<Layer,Batch> batches=new();
            private readonly Dictionary<Layer,Color> palette=new();
            private readonly float scale, build;

            internal Character(GameObject root,List<Object> owned,float height,float build,JObject options)
            {
                this.root=root;
                this.owned=owned;
                scale=height/1.76f;
                this.build=build;
                Color Swatch(string hex,string key=null)
                {
                    if (key!=null && options[key]!=null)
                    {
                        if (options[key].Type!=JTokenType.String) throw new ArgumentException("Use #RRGGBB for "+key);
                        hex=(string)options[key];
                    }
                    if (hex.Length!=7 || hex[0]!='#' || !ColorUtility.TryParseHtmlString(hex,out var color))
                        throw new ArgumentException("Use a six-digit #RRGGBB color.");
                    return color.linear;
                }
                palette[Layer.Jacket]=Swatch("#128C94","jacketColor");
                palette[Layer.Trousers]=Swatch("#354561","trouserColor");
                palette[Layer.Trim]=Swatch("#FFA43F","accentColor");
                palette[Layer.Lining]=Swatch("#185167");
                palette[Layer.Boots]=Swatch("#283347");
                palette[Layer.Sole]=Swatch("#D9DFD8");
                palette[Layer.Metal]=Swatch("#D5E5DF");
                palette[Layer.Straps]=Swatch("#202836");
                palette[Layer.Face]=palette[Layer.Skin]=Swatch("#DF9369","skinColor");
                palette[Layer.Hair]=Swatch("#342338","hairColor");
                palette[Layer.Locks]=Color.Lerp(palette[Layer.Hair],Swatch("#C77C62"),0.09f);
                palette[Layer.Ink]=Swatch("#251D2C");
                palette[Layer.Eyes]=Swatch("#32565C");
                palette[Layer.Mouth]=Swatch("#923E42");
                palette[Layer.Sclera]=Swatch("#FFF1DB");
            }

            // Adjust girth through the body. Preserve forearm length and facial proportions.
            private Vector3 Size(Vector3 p)
            {
                float head=Mathf.InverseLerp(1.49f,1.52f,p.y);
                float chest=1+(build-1)*Mathf.Lerp(0.78f,0.14f,head);
                p.x+=Mathf.Clamp(p.x,-0.21f,0.21f)*(chest-1);
                p.z*=1+(build-1)*Mathf.Lerp(0.85f,0.12f,head);
                return p*scale;
            }

            internal void Rig()
            {
                void Add(Bone b,Bone? parent,float x,float y,float z=0)
                {
                    var t=new GameObject(b.ToString()).transform;
                    t.SetParent(parent.HasValue ? bones[indices[parent.Value]] : root.transform,false);
                    t.position=Size(new Vector3(x,y,z));
                    indices.Add(b,bones.Count);
                    bones.Add(t);
                }
                Add(Bone.Hips,null,0,0.936f);
                Add(Bone.Spine,Bone.Hips,0,1.09f);
                Add(Bone.Chest,Bone.Spine,0,1.259f);
                Add(Bone.Neck,Bone.Chest,0,1.445f);
                Add(Bone.Head,Bone.Neck,0,1.515f);
                foreach (int s in new[] {-1,1})
                {
                    var upper=s<0?Bone.LeftUpperArm:Bone.RightUpperArm;
                    var lower=s<0?Bone.LeftLowerArm:Bone.RightLowerArm;
                    var thigh=s<0?Bone.LeftUpperLeg:Bone.RightUpperLeg;
                    var shin=s<0?Bone.LeftLowerLeg:Bone.RightLowerLeg;
                    Add(upper,Bone.Chest,s*0.189f,1.406f);
                    Add(lower,upper,s*0.489f,1.406f,-0.012f);
                    Add(s<0?Bone.LeftHand:Bone.RightHand,lower,s*0.724f,1.406f);
                    Add(thigh,Bone.Hips,s*0.085f,0.91f);
                    Add(shin,thigh,s*0.1f,0.506f,0.021f);
                    Add(s<0?Bone.LeftFoot:Bone.RightFoot,shin,s*0.102f,0.098f,-0.004f);
                }
                var description=new HumanDescription
                {
                    human=indices.Select(pair=>new HumanBone
                    {
                        humanName=HumanTrait.BoneName[(int)pair.Key], boneName=bones[pair.Value].name,
                        limit=new HumanLimit { useDefaultValues=true }
                    }).ToArray(),
                    skeleton=root.GetComponentsInChildren<Transform>().Select(t=>new SkeletonBone
                    {
                        name=t.name,position=t.localPosition,rotation=t.localRotation,scale=t.localScale
                    }).ToArray(),
                    upperArmTwist=0.5f,lowerArmTwist=0.5f,upperLegTwist=0.5f,lowerLegTwist=0.5f,
                    armStretch=0.05f,legStretch=0.05f,feetSpacing=0,hasTranslationDoF=false
                };
                var avatar=AvatarBuilder.BuildHumanAvatar(root,description);
                if (avatar!=null) owned.Add(avatar);
                if (avatar==null || !avatar.isValid || !avatar.isHuman)
                    throw new InvalidOperationException("Could not create a valid humanoid avatar.");
                avatar.name="Kestrel Humanoid";
                root.AddComponent<Animator>().avatar=avatar;
            }

            private BoneWeight Weight(Zone zone,Vector3 p)
            {
                BoneWeight Blend(Bone a,Bone b,float from,float to,float value)
                {
                    float t=Mathf.SmoothStep(0,1,Mathf.InverseLerp(from,to,value));
                    if (t>0.5f) { (a,b)=(b,a); t=1-t; }
                    return new BoneWeight { boneIndex0=indices[a],boneIndex1=indices[b],weight0=1-t,weight1=t };
                }
                bool left=p.x<0;
                if (zone==Zone.Head) return new BoneWeight { boneIndex0=indices[Bone.Head], weight0=1 };
                if (zone==Zone.Neck) return p.y<1.478f
                    ? Blend(Bone.Chest,Bone.Neck,1.413f,1.478f,p.y)
                    : Blend(Bone.Neck,Bone.Head,1.478f,1.545f,p.y);
                if (zone==Zone.Body) return p.y<1.14f
                    ? Blend(Bone.Hips,Bone.Spine,0.992f,1.14f,p.y)
                    : Blend(Bone.Spine,Bone.Chest,1.14f,1.305f,p.y);
                if (zone==Zone.Arm)
                {
                    var arm=left?Bone.LeftUpperArm:Bone.RightUpperArm;
                    var forearm=left?Bone.LeftLowerArm:Bone.RightLowerArm;
                    float x=Mathf.Abs(p.x);
                    if (x<0.32f) return Blend(Bone.Chest,arm,0.119f,0.259f,x);
                    if (x<0.608f) return Blend(arm,forearm,0.422f,0.556f,x);
                    return Blend(forearm,left?Bone.LeftHand:Bone.RightHand,0.681f,0.755f,x);
                }
                var thigh=left?Bone.LeftUpperLeg:Bone.RightUpperLeg;
                var shin=left?Bone.LeftLowerLeg:Bone.RightLowerLeg;
                if (p.y>0.7f) return Blend(Bone.Hips,thigh,0.965f,0.792f,p.y);
                if (p.y>0.3f) return Blend(thigh,shin,0.576f,0.436f,p.y);
                return Blend(shin,left?Bone.LeftFoot:Bone.RightFoot,0.177f,0.08f,p.y);
            }

            private Batch Get(Layer layer)
            {
                if (!batches.TryGetValue(layer,out var batch)) batches.Add(layer,batch=new Batch());
                return batch;
            }

            private int Vertex(Batch batch,Zone zone,Vector3 p,float u,float v)
            {
                int index=batch.Points.Count;
                batch.Points.Add(Size(p));
                batch.Weights.Add(Weight(zone,p));
                batch.UV.Add(new Vector2(u,v));
                return index;
            }

            private void Animate(Batch batch,string key,int index,Vector3 target)
            {
                if (!batch.Expressions.TryGetValue(key,out var deltas))
                    batch.Expressions.Add(key,deltas=new Dictionary<int,Vector3>());
                deltas[index]=Size(target)-batch.Points[index];
            }

            private readonly struct Ring
            {
                internal readonly Vector3 Center, A, B;
                internal Ring(Vector3 center,Vector3 a,Vector3 b) { Center=center; A=a; B=b; }
            }

            private static Ring Y(float y,float w,float d,float x=0,float z=0) =>
                new(new Vector3(x,y,z),Vector3.right*w,Vector3.forward*d);

            private static Ring Arm(int sign,float x,float y,float z,float h,float d) =>
                new(new Vector3(x*sign,y,z),Vector3.down*(sign*h),Vector3.forward*d);

            private static void Tri(Batch batch,int a,int b,int c)
            {
                batch.Triangles.Add(a); batch.Triangles.Add(b); batch.Triangles.Add(c);
            }

            private void Loft(Layer layer,Zone zone,int sides,params Ring[] rings)
            {
                var batch=Get(layer);
                int first=batch.Points.Count, stride=sides+1;
                for (int i=0;i<rings.Length;i++)
                {
                    var ring=rings[i];
                    for (int j=0;j<=sides;j++)
                    {
                        float theta=((j%sides)/(float)sides-0.5f)*2*Mathf.PI;
                        var point=ring.Center+ring.A*Mathf.Sin(theta)+ring.B*Mathf.Cos(theta);
                        int k=Vertex(batch,zone,point,j/(float)sides,i/(rings.Length-1f));
                        if (i==0 || j==0) continue;
                        Tri(batch,k-stride-1,k-stride,k);
                        Tri(batch,k-stride-1,k,k-1);
                    }
                }
                int lo=Vertex(batch,zone,rings[0].Center,0.5f,0);
                int hi=Vertex(batch,zone,rings[rings.Length-1].Center,0.5f,1);
                int last=first+(rings.Length-1)*stride;
                for (int i=0;i<sides;i++)
                {
                    Tri(batch,lo,first+i+1,first+i);
                    Tri(batch,hi,last+i,last+i+1);
                }
            }

            private void Oval(Layer layer,Zone zone,Vector3 center,Vector3 radii,int sides=10)
            {
                Ring Section(float h,float r) => Y(center.y+radii.y*h,radii.x*r,radii.z*r,center.x,center.z);
                Loft(layer,zone,sides,Section(-1,0.26f),Section(-0.71f,0.73f),Section(0,1),
                    Section(0.71f,0.73f),Section(1,0.26f));
            }

            private void Bar(Layer layer,Zone zone,Vector3 a,Vector3 b,float r,float end=0,int sides=8)
            {
                var axis=(b-a).normalized;
                var x=Vector3.Cross(axis,Mathf.Abs(axis.y)>0.9f ? Vector3.forward : Vector3.up).normalized;
                var z=Vector3.Cross(x,axis);
                if (end<=0) end=r;
                Loft(layer,zone,sides,new Ring(a,x*r,z*r),new Ring(b,x*end,z*end));
            }

            internal void Finish()
            {
                var shader=UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline?.defaultMaterial?.shader ??
                    Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit");
                if (shader==null) throw new InvalidOperationException("No compatible character shader.");
                var bind=bones.Select(t=>t.worldToLocalMatrix*root.transform.localToWorldMatrix).ToArray();
                foreach (var pair in batches)
                {
                    var key=pair.Key;
                    var batch=pair.Value;
                    var mesh=new Mesh { name="Kestrel "+key };
                    owned.Add(mesh);
                    mesh.SetVertices(batch.Points);
                    mesh.SetTriangles(batch.Triangles,0);
                    mesh.SetUVs(0,batch.UV);
                    mesh.RecalculateNormals();
                    mesh.RecalculateTangents();
                    mesh.bindposes=bind;
                    mesh.boneWeights=batch.Weights.ToArray();
                    foreach (var expression in batch.Expressions)
                    {
                        var deltas=new Vector3[batch.Points.Count];
                        foreach (var move in expression.Value) deltas[move.Key]=move.Value;
                        mesh.AddBlendShapeFrame(expression.Key,100,deltas,null,null);
                    }
                    var mat=new Material(shader) { name="Kestrel "+key };
                    owned.Add(mat);
                    if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor",palette[key]);
                    if (mat.HasProperty("_Color")) mat.SetColor("_Color",palette[key]);
                    if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness",0.22f);
                    if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness",0.22f);
                    var part=new GameObject(key.ToString());
                    part.transform.SetParent(root.transform,false);
                    var skin=part.AddComponent<SkinnedMeshRenderer>();
                    skin.sharedMesh=mesh;
                    skin.sharedMaterial=mat;
                    skin.bones=bones.ToArray();
                    skin.rootBone=bones[indices[Bone.Hips]];
                    skin.quality=SkinQuality.Bone4;
                    skin.updateWhenOffscreen=true;
                }
            }
        }
    }
}
