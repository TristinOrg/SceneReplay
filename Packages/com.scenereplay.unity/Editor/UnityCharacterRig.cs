using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Read humanoid bindings without rebinding, posing or modifying the selected hierarchy.</summary>
    public static class UnityCharacterRig
    {
        private static readonly Bone[] Roles = Enum.GetValues(typeof(Bone)).Cast<Bone>().Where(b=>b!=Bone.LastBone).ToArray();
        private static readonly Dictionary<string,Bone> Names = Aliases();

        private static Dictionary<string,Bone> Aliases()
        {
            var names = new Dictionary<string,Bone>(StringComparer.Ordinal);
            void Add(Bone role,params string[] variants)
            {
                foreach (string key in variants) names[key]=role;
            }
            void Side(Bone role,string word,string stem)
            {
                string shortSide=word.Substring(0,1);
                Add(role,word+stem,stem+word,shortSide+stem,stem+shortSide);
            }
            foreach (var role in Roles)
            {
                string name=role.ToString().ToLowerInvariant();
                if (name.StartsWith("left",StringComparison.Ordinal)) Side(role,"left",name.Substring(4));
                else if (name.StartsWith("right",StringComparison.Ordinal)) Side(role,"right",name.Substring(5));
                else Add(role,name);
            }
            Add(Bone.Hips,"hip","pelvis");
            Add(Bone.Spine,"spine00","spine01");
            Add(Bone.Chest,"spine1","spine02","thorax");
            Add(Bone.UpperChest,"spine2","spine03");
            Add(Bone.Neck,"neck01");
            Add(Bone.Head,"head01");
            foreach (string side in new[] { "left","right" })
            {
                void Alias(string role,params string[] alternatives)
                {
                    foreach (string stem in alternatives) Side(names[side+role],side,stem);
                }
                Alias("shoulder","clavicle","collar");
                Alias("upperarm","arm");
                Alias("lowerarm","forearm","elbow");
                Alias("hand","wrist");
                Alias("upperleg","upleg","thigh");
                Alias("lowerleg","leg","shin","calf","knee");
                Alias("foot","ankle");
                Alias("toes","toebase","toe","ball");
                foreach (string digit in new[] { "thumb","index","middle","ring","little" })
                {
                    string mixamo=digit=="little" ? "pinky" : digit;
                    Alias(digit+"proximal","hand"+mixamo+"1");
                    Alias(digit+"intermediate","hand"+mixamo+"2");
                    Alias(digit+"distal","hand"+mixamo+"3");
                }
            }
            return names;
        }

        private static string Key(string name)
        {
            int prefix=Math.Max(name.LastIndexOf(':'),name.LastIndexOf('|'));
            string key=new string(name.Substring(prefix+1).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            foreach (string tag in new[] { "mixamorig","bip","jbip","ccbase","def" })
            {
                if (!key.StartsWith(tag,StringComparison.Ordinal)) continue;
                int i=tag.Length;
                while (i<key.Length && char.IsDigit(key[i])) i++;
                return key.Substring(i);
            }
            return key;
        }

        private sealed class Mapping
        {
            internal readonly Dictionary<Bone,Transform> Bones = new();
            internal readonly HashSet<Bone> Humanoid = new();
            internal readonly JObject Ambiguous = new();
            internal readonly JArray Risks = new();
        }

        private static Mapping Map(GameObject root)
        {
            if (root==null) throw new ArgumentNullException(nameof(root));
            var transforms=root.GetComponentsInChildren<Transform>(true);
            if (transforms.Length>8192) throw new ArgumentException("shape.rig.limit: select a single character.");
            var result=new Mapping();
            var animators=root.GetComponentsInChildren<Animator>(true)
                .Where(a=>a.avatar!=null && a.avatar.isValid && a.avatar.isHuman).ToArray();
            if (animators.Length>1)
            {
                result.Risks.Add("multiple humanoid animators");
                return result;
            }
            var claimed=new HashSet<Transform>();
            var blocked=new HashSet<Bone>();
            var scope=root.transform;
            if (animators.Length==1)
            {
                var animator=animators[0];
                scope=animator.transform;
                foreach (var role in Roles)
                {
                    Transform bone;
                    try { bone=animator.GetBoneTransform(role); }
                    catch (InvalidOperationException)
                    {
                        result.Risks.Add("humanoid bindings unavailable");
                        break;
                    }
                    if (bone==null) continue;
                    if (!bone.IsChildOf(scope) || !claimed.Add(bone))
                    {
                        blocked.Add(role);
                        result.Risks.Add("invalid humanoid binding: "+role);
                        continue;
                    }
                    result.Humanoid.Add(role);
                    result.Bones.Add(role,bone);
                }
            }
            // A missing optional avatar bone may have a usable name. Never borrow a bone from
            // a sibling model, or let a name override the avatar or choose between duplicates.
            var candidates=new Dictionary<Bone,List<Transform>>();
            foreach (var t in transforms)
            {
                if (!t.IsChildOf(scope) || claimed.Contains(t) || !Names.TryGetValue(Key(t.name),out var role) ||
                    result.Bones.ContainsKey(role) || blocked.Contains(role)) continue;
                if (!candidates.TryGetValue(role,out var list)) candidates.Add(role,list=new List<Transform>());
                list.Add(t);
            }
            foreach (var pair in candidates)
            {
                if (pair.Value.Count==1) result.Bones.Add(pair.Key,pair.Value[0]);
                else result.Ambiguous[pair.Key.ToString()]=new JArray(pair.Value.Select(t=>"unity:"+t.GetInstanceID()));
            }
            return result;
        }

        /// <summary>Only unique, in-scope transforms are returned. Inspect Analyze for unresolved roles.</summary>
        public static Dictionary<Bone,Transform> Resolve(GameObject root) => Map(root).Bones;

        public static JObject Analyze(GameObject root)
        {
            var map=Map(root);
            var bones=new JObject();
            var missing=new JArray();
            var lengths=new JObject();
            foreach (var role in Roles)
            {
                if (!map.Bones.TryGetValue(role,out var t))
                {
                    if (HumanTrait.RequiredBone((int)role)) missing.Add(role.ToString());
                    continue;
                }
                int parent=HumanTrait.GetParentBone((int)role);
                while (parent>=0 && !map.Bones.ContainsKey((Bone)parent)) parent=HumanTrait.GetParentBone(parent);
                if (parent>=0 && !t.IsChildOf(map.Bones[(Bone)parent]))
                    map.Risks.Add("broken chain: "+(Bone)parent+" -> "+role);
                var position=t.position;
                if (!float.IsFinite(position.sqrMagnitude)) map.Risks.Add("nonfinite position: "+role);
                bones[role.ToString()]=new JObject {
                    ["id"]="unity:"+t.GetInstanceID(), ["name"]=t.name,
                    ["path"]=AnimationUtility.CalculateTransformPath(t,root.transform),
                    ["source"]=map.Humanoid.Contains(role) ? "humanoid" : "name",
                    ["worldPosition"]=float.IsFinite(position.sqrMagnitude) ? new JArray(position.x,position.y,position.z) : null
                };
            }
            // Distances follow the current pose in Unity world units. No rest pose is imposed.
            void Measure(string name,params Bone[] chain)
            {
                if (chain.Any(b=>!map.Bones.ContainsKey(b))) return;
                float value=0;
                for (int i=1;i<chain.Length;i++)
                    value+=Vector3.Distance(map.Bones[chain[i-1]].position,map.Bones[chain[i]].position);
                if (float.IsFinite(value)) lengths[name]=value;
            }
            Measure("shoulderWidth",Bone.LeftUpperArm,Bone.RightUpperArm);
            Measure("hipWidth",Bone.LeftUpperLeg,Bone.RightUpperLeg);
            Measure("handSpan",Bone.LeftHand,Bone.RightHand);
            Measure("leftArmLength",Bone.LeftUpperArm,Bone.LeftLowerArm,Bone.LeftHand);
            Measure("rightArmLength",Bone.RightUpperArm,Bone.RightLowerArm,Bone.RightHand);
            Measure("leftLegLength",Bone.LeftUpperLeg,Bone.LeftLowerLeg,Bone.LeftFoot);
            Measure("rightLegLength",Bone.RightUpperLeg,Bone.RightLowerLeg,Bone.RightFoot);
            if (map.Bones.TryGetValue(Bone.Head,out var head) && map.Bones.TryGetValue(Bone.LeftFoot,out var left) &&
                map.Bones.TryGetValue(Bone.RightFoot,out var right))
            {
                float height=Vector3.Dot(head.position-(left.position+right.position)*0.5f,root.transform.up);
                if (float.IsFinite(height)) lengths["headToFeetHeight"]=height;
            }
            if (map.Bones.TryGetValue(Bone.LeftUpperArm,out var la) && map.Bones.TryGetValue(Bone.RightUpperArm,out var ra) &&
                map.Bones.TryGetValue(Bone.LeftUpperLeg,out var ll) && map.Bones.TryGetValue(Bone.RightUpperLeg,out var rl) &&
                Vector3.Dot(la.position-ra.position,ll.position-rl.position)<0)
                map.Risks.Add("opposite left/right ordering of upper arms and thighs in current pose");
            return new JObject {
                ["valid"]=bones.Count>0 && map.Risks.Count==0 && map.Ambiguous.Count==0,
                ["complete"]=missing.Count==0, ["bones"]=bones, ["missing"]=missing,
                ["ambiguous"]=map.Ambiguous, ["risks"]=map.Risks, ["measurements"]=lengths
            };
        }
    }
}
