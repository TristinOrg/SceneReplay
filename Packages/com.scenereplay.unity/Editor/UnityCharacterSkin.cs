using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Inspect live blend weights and immutable mesh skinning data without baking a pose.</summary>
    public static class UnityCharacterSkin
    {
        private sealed class Budget
        {
            internal int Bones=32768, Shapes=8192, Frames=65536, Vertices=4000000, Influences=16000000;

            internal static void Spend(ref int remaining,int count)
            {
                if (count<0 || count>remaining)
                    throw new ArgumentException("shape.skin.limit: narrow the selection to a smaller character.");
                remaining-=count;
            }
        }

        public static JObject Analyze(GameObject root,bool includeBindings=true)
        {
            if (root==null) throw new ArgumentNullException(nameof(root));
            var renderers=root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (renderers.Length>512) throw new ArgumentException("shape.skin.limit: too many skinned renderers.");
            var budget=new Budget();
            var skins=new JArray();
            bool valid=true;
            foreach (var renderer in renderers)
            {
                var row=Describe(renderer.transform,root.transform);
                var issues=new JArray();
                var shapes=new JArray();
                var bones=new JArray();
                row["issues"]=issues;
                row["blendShapes"]=shapes;
                if (includeBindings) row["bones"]=bones;
                var mesh=renderer.sharedMesh;
                if (mesh==null) issues.Add("missing mesh");
                else
                {
                    row["mesh"]=mesh.name;
                    row["vertices"]=mesh.vertexCount;
                    row["readable"]=mesh.isReadable;
                    if (mesh.vertexCount==0) issues.Add("empty mesh");
                    Budget.Spend(ref budget.Vertices,mesh.vertexCount);
                    InspectShapes(renderer,mesh,shapes,issues,budget);
                    var rootBone=renderer.rootBone;
                    if (rootBone!=null)
                    {
                        if (!rootBone.IsChildOf(root.transform)) issues.Add("root bone outside selection");
                        else row["rootBone"]=Describe(rootBone,root.transform);
                    }
                    try
                    {
                        var targets=renderer.bones;
                        // GetBindposes and the two weight views borrow mesh storage. No allocator owns a copy.
                        var poses=mesh.GetBindposes();
                        int count=Math.Max(targets.Length,poses.Length);
                        Budget.Spend(ref budget.Bones,count);
                        row["boneCount"]=targets.Length;
                        row["bindPoseCount"]=poses.Length;
                        if (targets.Length!=poses.Length) issues.Add("bone and bind pose counts differ");
                        for (int i=0;i<count;i++)
                        {
                            var target=i<targets.Length ? targets[i] : null;
                            bool inside=target!=null && target.IsChildOf(root.transform);
                            JObject bone=null;
                            if (includeBindings)
                            {
                                bone=inside ? Describe(target,root.transform) : new JObject();
                                bone["index"]=i;
                                bones.Add(bone);
                            }
                            if (target==null) issues.Add("missing bone "+i);
                            else if (!inside) issues.Add("bone outside selection "+i);
                            if (i<poses.Length)
                            {
                                var pose=poses[i];
                                if (includeBindings)
                                {
                                    var values=new JArray();
                                    for (int r=0;r<4;r++)
                                        for (int c=0;c<4;c++)
                                            values.Add(Number(pose[r,c]));
                                    bone["bindPose"]=values;
                                }
                                if (!float.IsFinite(pose.determinant) || pose.determinant==0 ||
                                    Mathf.Abs(pose.m30)+Mathf.Abs(pose.m31)+Mathf.Abs(pose.m32)+Mathf.Abs(pose.m33-1)>1e-5f)
                                    issues.Add("invalid bind pose "+i);
                            }
                        }
                        row["weights"]=InspectWeights(mesh,targets.Length,count>0,issues,budget);
                        if (count==0 && shapes.Count==0) issues.Add("no skin or blend shape channels");
                    }
                    catch (Exception ex) when (ex is UnityException || ex is InvalidOperationException)
                    {
                        issues.Add("cannot read mesh skin data: "+ex.Message);
                    }
                }
                row["valid"]=issues.Count==0;
                valid &= issues.Count==0;
                skins.Add(row);
            }
            return new JObject { ["valid"]=valid, ["skins"]=skins, ["bindingsIncluded"]=includeBindings };
        }

        private static JObject Describe(Transform t,Transform root) => new() {
            ["id"]="unity:"+t.GetInstanceID(), ["name"]=t.name,
            ["path"]=AnimationUtility.CalculateTransformPath(t,root)
        };

        private static JToken Number(float n) => float.IsFinite(n) ? new JValue(n) : JValue.CreateNull();

        private static void InspectShapes(SkinnedMeshRenderer renderer,Mesh mesh,JArray shapes,JArray issues,Budget budget)
        {
            Budget.Spend(ref budget.Shapes,mesh.blendShapeCount);
            var names=new HashSet<string>(StringComparer.Ordinal);
            for (int i=0;i<mesh.blendShapeCount;i++)
            {
                string name=mesh.GetBlendShapeName(i);
                float weight=renderer.GetBlendShapeWeight(i);
                int count=mesh.GetBlendShapeFrameCount(i);
                Budget.Spend(ref budget.Frames,count);
                var frames=new JArray();
                // Neutral (zero) is available even if the mesh has only a single 100% frame.
                float min=0, max=0, previous=float.NegativeInfinity;
                bool valid=!string.IsNullOrWhiteSpace(name) && names.Add(name) && count>0 && float.IsFinite(weight);
                for (int j=0;j<count;j++)
                {
                    float value=mesh.GetBlendShapeFrameWeight(i,j);
                    frames.Add(Number(value));
                    if (!float.IsFinite(value) || value<=previous) valid=false;
                    else
                    {
                        min=Math.Min(min,value);
                        max=Math.Max(max,value);
                    }
                    previous=value;
                }
                if (!valid) issues.Add("invalid or ambiguous blend shape "+i);
                shapes.Add(new JObject { ["index"]=i, ["name"]=name, ["weight"]=Number(weight),
                    ["min"]=min, ["max"]=max, ["frameWeights"]=frames, ["extrapolated"]=weight<min || weight>max });
            }
        }

        private static JObject InspectWeights(Mesh mesh,int boneCount,bool bound,JArray issues,Budget budget)
        {
            // Mesh.boneWeights truncates to four influences and can hide corrupt tail indices.
            var counts=mesh.GetBonesPerVertex();
            var weights=mesh.GetAllBoneWeights();
            Budget.Spend(ref budget.Influences,weights.Length);
            int cursor=0, max=0, overFour=0, unweighted=0, badSums=0, badIndices=0, badValues=0, duplicates=0;
            double error=0;
            var visited=new int[boneCount];
            bool required=bound || weights.Length!=0;
            bool layout=counts.Length==mesh.vertexCount || (!required && counts.Length==0);
            for (int i=0;layout && i<counts.Length;i++)
            {
                int count=counts[i];
                if (count>weights.Length-cursor) { layout=false; break; }
                if (count==0)
                {
                    if (required) unweighted++;
                    continue;
                }
                max=Math.Max(max,count);
                if (count>4) overFour++;
                double sum=0;
                for (int j=0;j<count;j++)
                {
                    var influence=weights[cursor++];
                    int index=influence.boneIndex;
                    if (index<0 || index>=boneCount) badIndices++;
                    else if (visited[index]==i+1) duplicates++;
                    else visited[index]=i+1;
                    if (!float.IsFinite(influence.weight) || influence.weight<=0 || influence.weight>1) badValues++;
                    else sum+=influence.weight;
                }
                double deviation=Math.Abs(1-sum);
                error=Math.Max(error,deviation);
                // Allow one unit of 16-bit normalized quantization per influence.
                if (deviation>Math.Max(0.0001,count/65535.0)) badSums++;
            }
            if (!layout || cursor!=weights.Length) issues.Add("weight counts do not match vertices or influences");
            if (unweighted>0) issues.Add("unweighted vertices");
            if (badIndices>0) issues.Add("bone index outside palette");
            if (badValues>0) issues.Add("invalid influence weight");
            if (badSums>0) issues.Add("unnormalized vertex weights");
            if (duplicates>0) issues.Add("duplicate bone influences");
            return new JObject {
                ["influences"]=weights.Length, ["maxInfluences"]=max, ["overFourVertices"]=overFour,
                ["unweightedVertices"]=unweighted, ["invalidIndices"]=badIndices, ["invalidWeights"]=badValues,
                ["duplicateInfluences"]=duplicates, ["unnormalizedVertices"]=badSums, ["maxSumError"]=error
            };
        }
    }
}
