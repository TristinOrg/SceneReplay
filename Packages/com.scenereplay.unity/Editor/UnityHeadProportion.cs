using System;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Measure the actual skinned silhouette along character up, including weighted hair.</summary>
    internal static class UnityHeadProportion
    {
        private static (float floor,float chin,float crown,float ratio) Measure(GameObject root,Transform head)
        {
            var up=root.transform.up;
            float floor=float.PositiveInfinity, chin=floor, crown=float.NegativeInfinity, top=crown;
            int samples=0;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!skin.enabled || skin.sharedMesh==null) continue;
                var mesh=skin.sharedMesh;
                var bones=skin.bones;
                var points=UnityCharacterGeometry.Positions(skin,mesh);
                var counts=mesh.GetBonesPerVertex();
                var weights=mesh.GetAllBoneWeights();
                int offset=0;
                for (int i=0;i<points.Length;i++)
                {
                    float h=Vector3.Dot(points[i]-root.transform.position,up);
                    floor=Mathf.Min(floor,h);
                    top=Mathf.Max(top,h);
                    float influence=0;
                    if (counts.Length!=points.Length) continue;
                    for (int k=0;k<counts[i];k++)
                    {
                        var w=weights[offset++];
                        if (bones[w.boneIndex].IsChildOf(head)) influence+=w.weight;
                    }
                    if (influence<0.75f) continue;
                    samples++;
                    chin=Mathf.Min(chin,h);
                    crown=Mathf.Max(crown,h);
                }
            }
            if (samples<3 || crown-chin<1e-5f || chin-floor<1e-5f || top-crown>(crown-chin)*0.025f)
                throw new ArgumentException("shape.character.head: need an upright skinned character with head uppermost.");
            return (floor,chin,crown,(top-floor)/(crown-chin));
        }

        internal static JObject Fit(GameObject root,Transform head,float target)
        {
            if (head==root.transform || head.parent==null)
                throw new ArgumentException("shape.character.head: expected a separate head joint.");
            var before=Measure(root,head);
            var initial=head.localScale;
            float factor=(before.ratio-1)/(target-1);
            if (factor<0.35f || factor>3.5f || !float.IsFinite(factor))
                throw new ArgumentException("shape.character.head: target outside the supported scale range.");
            Undo.RecordObject(head,"Fit head proportion");
            // Anchor the lower envelope instead of scaling the head into the collar.
            head.localScale=initial*factor;
            for (int pass=0;pass<3;pass++)
            {
                var current=Measure(root,head);
                head.position+=root.transform.up*(before.chin-current.chin);
                current=Measure(root,head);
                if (Mathf.Abs(current.ratio-target)<0.01f) break;
                factor*= (current.ratio-1)/(target-1);
                if (factor<0.35f || factor>3.5f || !float.IsFinite(factor)) break;
                head.localScale=initial*factor;
            }
            var after=Measure(root,head);
            float tolerance=(before.crown-before.floor)*0.001f;
            if (Mathf.Abs(after.ratio-target)>0.02f || Mathf.Abs(after.floor-before.floor)>tolerance ||
                Mathf.Abs(after.chin-before.chin)>tolerance)
                throw new InvalidOperationException("shape.character.head: cannot preserve chin and foot positions.");
            PrefabUtility.RecordPrefabInstancePropertyModifications(head);
            return new JObject { ["kind"]="headRatio",["before"]=before.ratio,["after"]=after.ratio,
                ["factor"]=factor,["chinDrift"]=after.chin-before.chin,["floorDrift"]=after.floor-before.floor };
        }
    }
}
