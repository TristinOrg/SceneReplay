using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Character operations for both preview copies and live instances.</summary>
    public static class UnityCharacterEdits
    {
        /// <summary>Check all requests, then write and measure in order. The caller owns the Undo group and rollback.</summary>
        public static JArray Apply(GameObject root, JArray edits)
        {
            UnityModelEdit.RequireScene(root);
            if (edits == null || edits.Count < 1 || edits.Count > 32)
                throw new ArgumentException("shape.character.limit: supply 1 to 32 edits.");
            var operations = new List<Func<JObject>>();
            var targets = new HashSet<string>();
            Dictionary<Bone,Transform> rig = null;
            void Claim(string key)
            {
                if (!targets.Add(key)) throw new ArgumentException("shape.character.duplicate: combine edits to " + key);
            }
            foreach (var token in edits)
            {
                if (token is not JObject edit) throw new ArgumentException("shape.character.edit: expected an object.");
                string kind = Text(edit,"kind");
                if (kind == "wardrobe")
                {
                    Fields(edit,"name","weight");
                    string channel=Text(edit,"name");
                    float value=Number(edit["weight"],0,100);
                    var skins=root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                        .Where(s=>s.sharedMesh!=null && s.sharedMesh.GetBlendShapeIndex(channel)>=0).ToArray();
                    if (skins.Length<2 || skins.Length>64)
                        throw new ArgumentException("shape.character.wardrobe: expected 2 to 64 matching morph channels.");
                    foreach (var target in skins)
                    {
                        var m=target.sharedMesh;
                        int index=m.GetBlendShapeIndex(channel);
                        if (!Enumerable.Range(0,m.GetBlendShapeFrameCount(index)).Any(k=>m.GetBlendShapeFrameWeight(index,k)>=value))
                            throw new ArgumentException("shape.character.wardrobe: incompatible morph ranges.");
                        Claim("blendShape:" + target.GetInstanceID() + ":" + channel);
                    }
                    operations.Add(()=>new JObject { ["kind"]="wardrobe",["name"]=channel,
                        ["linked"]=new JArray(skins.Select(s=>Blend(root,s,channel,value))) });
                    continue;
                }
                if (kind == "blendShape")
                {
                    Fields(edit,"name","weight","renderer");
                    string name = Text(edit,"name");
                    float weight = Number(edit["weight"],0,100);
                    string selector = edit["renderer"] == null ? null : Text(edit,"renderer");
                    var skin = ResolveSkin(root,name,selector);
                    var mesh = skin.sharedMesh;
                    int shape = mesh.GetBlendShapeIndex(name);
                    float maximum = 0;
                    for (int i = 0; i < mesh.GetBlendShapeFrameCount(shape); i++)
                    {
                        float frame = mesh.GetBlendShapeFrameWeight(shape,i);
                        if (!float.IsFinite(frame)) throw new ArgumentException("shape.character.weight: invalid frame.");
                        maximum = Mathf.Max(maximum,frame);
                    }
                    if (weight > maximum)
                        throw new ArgumentException("shape.character.weight: exceeds authored range for " + name);
                    Claim("blendShape:" + skin.GetInstanceID() + ":" + name);
                    operations.Add(() => Blend(root,skin,name,weight));
                    continue;
                }
                rig ??= UnityCharacterRig.Resolve(root);
                if (kind == "headRatio")
                {
                    Fields(edit,"heads");
                    Claim(kind);
                    if (token!=edits.Last)
                        throw new ArgumentException("shape.character.head: fit proportions as the final step.");
                    var head=ResolveBone(rig,"Head");
                    float ratio=Number(edit["heads"],3,10);
                    operations.Add(()=>UnityHeadProportion.Fit(root,head,ratio));
                    continue;
                }
                if (kind == "pose")
                {
                    Fields(edit,"bone","mirror","euler");
                    string bone = Text(edit,"bone");
                    if (edit["euler"] is not JArray angles || angles.Count != 3 ||
                        (edit["mirror"] != null && edit["mirror"].Type != JTokenType.Boolean))
                        throw new ArgumentException("shape.character.pose: supply euler [x,y,z] and optional boolean mirror.");
                    var delta = Quaternion.Euler(Number(angles[0],-180,180),Number(angles[1],-180,180),Number(angles[2],-180,180));
                    var source = ResolveBone(rig,bone);
                    Claim("pose:" + bone);
                    Transform peer = null;
                    string opposite = null;
                    if ((bool?)edit["mirror"] == true)
                    {
                        opposite = bone.StartsWith("Left",StringComparison.Ordinal) ? "Right" + bone.Substring(4) :
                            bone.StartsWith("Right",StringComparison.Ordinal) ? "Left" + bone.Substring(5) :
                            throw new ArgumentException("shape.character.mirror: select a left or right bone.");
                        peer = ResolveBone(rig,opposite);
                        Independent(source,peer);
                        Claim("pose:" + opposite);
                    }
                    operations.Add(() => Pose(root.transform,bone,source,opposite,peer,delta));
                    continue;
                }
                Fields(edit,"factor");
                float factor = Number(edit["factor"],0.5f,2);
                Claim(kind);
                operations.Add(Proportion(rig,kind,factor));
            }
            var changes = new JArray();
            foreach (var write in operations) changes.Add(write());
            return changes;
        }

        private static string Text(JObject edit, string key)
        {
            if (edit[key]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)edit[key]) ||
                ((string)edit[key]).Length > 512)
                throw new ArgumentException("shape.character.text: expected " + key);
            return (string)edit[key];
        }

        private static void Fields(JObject edit, params string[] allowed)
        {
            if (edit.Properties().Any(p => p.Name != "kind" && !allowed.Contains(p.Name)))
                throw new ArgumentException("shape.character.edit: unknown field.");
        }

        private static float Number(JToken value, float min, float max)
        {
            if (value == null || value.Type is not (JTokenType.Float or JTokenType.Integer) ||
                !double.IsFinite((double)value) || (double)value < min || (double)value > max)
                throw new ArgumentException($"shape.character.range: expected a finite value in [{min},{max}].");
            return (float)value;
        }

        private static Transform ResolveBone(Dictionary<Bone,Transform> rig, string name)
        {
            if (!Enum.TryParse<Bone>(name,out var key) || key == Bone.LastBone || key.ToString() != name ||
                !rig.TryGetValue(key,out var result) || result == null)
                throw new ArgumentException("shape.character.bone: missing or ambiguous " + name);
            int parent = HumanTrait.GetParentBone((int)key);
            while (parent >= 0 && !rig.ContainsKey((Bone)parent)) parent = HumanTrait.GetParentBone(parent);
            if (parent >= 0 && !result.IsChildOf(rig[(Bone)parent]))
                throw new ArgumentException("shape.character.chain: broken chain at " + name);
            return result;
        }

        private static void Independent(Transform left, Transform right)
        {
            if (left.IsChildOf(right) || right.IsChildOf(left))
                throw new ArgumentException("shape.character.chain: expected independent left and right branches.");
        }

        private static SkinnedMeshRenderer ResolveSkin(GameObject root, string name, string selector)
        {
            var matches = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s =>
                s.sharedMesh != null && s.sharedMesh.GetBlendShapeIndex(name) >= 0 &&
                (selector == null || selector == s.name || selector == "unity:" + s.transform.GetInstanceID() ||
                selector == AnimationUtility.CalculateTransformPath(s.transform,root.transform))).Take(2).ToArray();
            if (matches.Length != 1)
                throw new ArgumentException("shape.character.blendShape: select one renderer containing " + name);
            return matches[0];
        }

        private static JObject Blend(GameObject root, SkinnedMeshRenderer skin, string name, float weight)
        {
            int index = skin.sharedMesh.GetBlendShapeIndex(name);
            float before = skin.GetBlendShapeWeight(index);
            if (!float.IsFinite(before)) throw new ArgumentException("shape.character.weight: invalid initial weight.");
            Undo.RecordObject(skin,"Character expression");
            skin.SetBlendShapeWeight(index,weight);
            PrefabUtility.RecordPrefabInstancePropertyModifications(skin);
            float after = skin.GetBlendShapeWeight(index);
            if (after != weight) throw new InvalidOperationException("shape.character.weight: weight mismatch.");
            return new JObject { ["kind"]="blendShape", ["name"]=name,
                ["renderer"]=AnimationUtility.CalculateTransformPath(skin.transform,root.transform),
                ["before"]=before, ["after"]=after };
        }

        private static JObject Pose(Transform root, string bone, Transform source, string opposite, Transform peer, Quaternion delta)
        {
            var rotations = new JArray();
            void Rotate(string label, Transform target, Quaternion increment)
            {
                var before = target.localRotation;
                var expected = before * increment;
                Undo.RecordObject(target,"Character pose");
                target.localRotation = expected;
                PrefabUtility.RecordPrefabInstancePropertyModifications(target);
                var after = target.localRotation;
                if (!(Mathf.Abs(Quaternion.Dot(after,expected)) >= 0.999999f))
                    throw new InvalidOperationException("shape.character.pose: rotation mismatch.");
                rotations.Add(new JObject { ["bone"]=label, ["before"]=UnityMeshRegions.Vec(before.eulerAngles),
                    ["after"]=UnityMeshRegions.Vec(after.eulerAngles) });
            }
            if (peer != null)
            {
                // Reflect the rotation in the character's YZ plane, accounting for different bind axes.
                var a = Quaternion.Inverse(root.rotation) * source.rotation;
                var b = Quaternion.Inverse(root.rotation) * peer.rotation;
                var d = a * delta * Quaternion.Inverse(a);
                var mirrored = new Quaternion(d.x,-d.y,-d.z,d.w);
                Rotate(opposite,peer,Quaternion.Inverse(b) * mirrored * b);
            }
            Rotate(bone,source,delta);
            return new JObject { ["kind"]="pose", ["bone"]=bone, ["rotations"]=rotations };
        }

        private static Func<JObject> Proportion(Dictionary<Bone,Transform> rig, string kind, float factor)
        {
            Transform Get(Bone bone) => ResolveBone(rig,bone.ToString());
            Transform[] Chain(params Bone[] bones)
            {
                var joints = bones.Select(Get).ToArray();
                for (int i = 1; i < joints.Length; i++)
                    if (joints[i] == joints[i-1] || !joints[i].IsChildOf(joints[i-1]))
                        throw new ArgumentException("shape.character.chain: broken chain at " + bones[i]);
                return joints;
            }
            Transform[][] chains;
            Transform hips = null;
            switch (kind)
            {
                case "armLength":
                    chains = new[] { Chain(Bone.LeftUpperArm,Bone.LeftLowerArm,Bone.LeftHand),
                        Chain(Bone.RightUpperArm,Bone.RightLowerArm,Bone.RightHand) };
                    break;
                case "legLength":
                    hips = Get(Bone.Hips);
                    chains = new[] { Chain(Bone.LeftUpperLeg,Bone.LeftLowerLeg,Bone.LeftFoot),
                        Chain(Bone.RightUpperLeg,Bone.RightLowerLeg,Bone.RightFoot) };
                    if (chains.Any(c => c[0] == hips || !c[0].IsChildOf(hips)))
                        throw new ArgumentException("shape.character.chain: both legs must descend from Hips.");
                    break;
                case "torsoLength":
                    var torso = new List<Bone> { Bone.Hips,Bone.Spine };
                    foreach (var optional in new[] { Bone.Chest,Bone.UpperChest,Bone.Neck })
                        if (rig.ContainsKey(optional)) torso.Add(optional);
                    chains = new[] { Chain(torso.ToArray()) };
                    break;
                case "shoulderWidth":
                    var left = Get(Bone.LeftUpperArm);
                    var right = Get(Bone.RightUpperArm);
                    Independent(left,right);
                    chains = new[] { new[] { left,right } };
                    break;
                default:
                    throw new ArgumentException("shape.character.kind: unsupported edit " + kind);
            }
            if (chains.Length == 2) Independent(chains[0][0],chains[1][0]);
            return () => Resize(chains,hips,kind,factor);
        }

        private static void Position(Transform joint, Vector3 local)
        {
            if (!float.IsFinite(local.sqrMagnitude)) throw new ArgumentException("shape.character.position: invalid joint.");
            Undo.RecordObject(joint,"Character proportions");
            joint.localPosition = local;
            PrefabUtility.RecordPrefabInstancePropertyModifications(joint);
        }

        private static void Move(Transform joint, Vector3 offset)
        {
            var parent = joint.parent;
            Position(joint,joint.localPosition + (parent == null ? offset : parent.InverseTransformVector(offset)));
        }

        private static JObject Resize(Transform[][] chains, Transform hips, string kind, float factor)
        {
            float[] Measure() => chains.SelectMany(c => c.Skip(1).Select((t,i) =>
                Vector3.Distance(t.position,c[i].position))).ToArray();
            var before = Measure();
            if (before.Any(x => !float.IsFinite(x) || x <= 1e-6f))
                throw new ArgumentException("shape.character.length: degenerate bone segment.");
            var feet = hips == null ? null : chains.Select(c => c.Last().position).ToArray();
            if (kind == "shoulderWidth")
            {
                var pair = chains[0];
                var delta = (pair[1].position-pair[0].position) * ((factor-1)*0.5f);
                Move(pair[0],-delta);
                Move(pair[1],delta);
            }
            else
            {
                // Scale offsets, including twist/helper joints, without changing bind poses or hand/foot scale.
                foreach (var chain in chains)
                    for (var joint = chain.Last(); joint != chain[0]; joint = joint.parent)
                        Position(joint,joint.localPosition * factor);
            }
            var result = new JObject { ["kind"]=kind, ["factor"]=factor, ["before"]=new JArray(before) };
            if (hips != null)
            {
                Vector3 Correction(int side) => feet[side]-chains[side].Last().position;
                // Move the pelvis once, compensating any asymmetric stance separately on each side.
                Move(hips,(Correction(0)+Correction(1))*0.5f);
                for (int i = 0; i < 2; i++) Move(chains[i][0],Correction(i));
                float drift = Mathf.Max(Correction(0).magnitude,Correction(1).magnitude);
                if (!(drift <= Mathf.Max(1e-5f,before.Max()*1e-4f)))
                    throw new InvalidOperationException("shape.character.feet: could not preserve foot positions.");
                result["footDrift"] = drift;
            }
            var after = Measure();
            for (int i = 0; i < before.Length; i++)
                if (!float.IsFinite(after[i]) || Mathf.Abs(after[i]/before[i]-factor) > 1e-4f)
                    throw new InvalidOperationException("shape.character.length: segment mismatch.");
            result["after"] = new JArray(after);
            return result;
        }
    }
}
