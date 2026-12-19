using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Stage a constrained slider or hinge stroke in the reference part's frame.</summary>
    public static class UnityJointMotion
    {
        public static JObject Preview(GameObject root,string json)
        {
            UnityEditPreview.Clear();
            UnityModelEdit.RequireScene(root);
            var doc=JObject.Parse(json,new JsonLoadSettings { DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error });
            if (doc.Properties().Any(p=>p.Name is not ("moving" or "reference" or "kind" or "axis" or "pivot" or "value" or "min" or "max")))
                throw new ArgumentException("Unknown joint field.");
            float Number(string field)
            {
                var n=doc[field];
                if (n==null || n.Type is not (JTokenType.Float or JTokenType.Integer) || !float.IsFinite((float)n))
                    throw new ArgumentException("Expected finite joint "+field);
                return (float)n;
            }
            bool hinge=(string)doc["kind"] switch
            {
                "hinge"=>true, "slider"=>false, _=>throw new ArgumentException("Expected hinge or slider.")
            };
            float amount=Number("value"), min=Number("min"), max=Number("max");
            if (amount==0 || min>0 || max<0 || amount<min || amount>max || Mathf.Abs(amount)>(hinge?180:10))
                throw new ArgumentException("Stroke outside limits relative to the current pose.");
            var model=root.GetComponent<UnityShapeModel>();
            string id=(string)doc["moving"] ?? "", anchor=(string)doc["reference"] ?? "";
            var t=UnityModelEdit.Resolve(root,model,id);
            var reference=UnityModelEdit.Resolve(root,model,anchor);
            if (reference.IsChildOf(t) || t.parent==null || !t.gameObject.activeInHierarchy ||
                t.GetComponentsInChildren<MeshRenderer>().Length==0 || root.GetComponentInChildren<SkinnedMeshRenderer>()!=null)
                throw new ArgumentException("Select a static moving subtree and an independent reference.");
            var world=reference.localToWorldMatrix;
            var before=t.localToWorldMatrix;
            var parent=t.parent.localToWorldMatrix;
            if (Mathf.Abs(parent.determinant)<1e-9f || Mathf.Abs(world.determinant)<1e-9f)
                throw new ArgumentException("Singular assembly frame.");
            if (hinge)
            {
                var s=parent.lossyScale;
                if (s.x<=0 || Mathf.Abs(s.x-s.y)>1e-5f*s.x || Mathf.Abs(s.x-s.z)>1e-5f*s.x ||
                    Mathf.Abs(Vector3.Dot(parent.GetColumn(0).normalized,parent.GetColumn(1).normalized))>1e-5f ||
                    Mathf.Abs(Vector3.Dot(parent.GetColumn(0).normalized,parent.GetColumn(2).normalized))>1e-5f ||
                    Mathf.Abs(Vector3.Dot(parent.GetColumn(1).normalized,parent.GetColumn(2).normalized))>1e-5f)
                    throw new ArgumentException("Hinges require a rigid or uniformly scaled parent.");
            }
            var axis=reference.TransformDirection(UnityRegionEdit.Vector(doc["axis"],Vector3.zero)).normalized;
            var pivot=reference.TransformPoint(UnityRegionEdit.Vector(doc["pivot"],Vector3.zero));
            if (axis.sqrMagnitude<0.99f || !float.IsFinite(pivot.sqrMagnitude)) throw new ArgumentException("Invalid joint axis or pivot.");
            var rotation=hinge?Quaternion.AngleAxis(amount,axis):Quaternion.identity;
            var nextPosition=hinge ? pivot+rotation*(t.position-pivot) : t.position+axis*amount;
            var nextRotation=Quaternion.Inverse(t.parent.rotation)*rotation*t.rotation;
            var patch=new ShapePatchDocument();
            patch.Operations.Add(new ShapePatchOperation { Kind=ShapePatchOperationKind.UpdateNode,NodeId=id,
                Update=new ShapeNodeUpdate { Transform=new ShapeTransform {
                    Position=t.parent.InverseTransformPoint(nextPosition).ToForge(),
                    EulerAngles=nextRotation.eulerAngles.ToForge(), Scale=t.localScale.ToForge() } } });
            var edit=new UnityModelEdit(root,patch);
            int samples=Mathf.Clamp(Mathf.CeilToInt(Mathf.Abs(amount)/(hinge?5:0.05f)),2,36);
            void CheckStroke()
            {
                if (reference==null || t==null || !world.Equals(reference.localToWorldMatrix) ||
                    !before.Equals(t.localToWorldMatrix) || UnityModelEdit.Resolve(root,model,id)!=t ||
                    UnityModelEdit.Resolve(root,model,anchor)!=reference)
                    throw new InvalidOperationException("Joint frame changed after preview.");
                edit.Check();
                // Virtual transforms leave the scene and the Undo stack untouched.
                var original=new Dictionary<(string,string),int>();
                for (int i=0;i<=samples;i++)
                {
                    float distance=amount*i/samples;
                    var matrix=hinge ? Matrix4x4.Translate(pivot)*Matrix4x4.Rotate(Quaternion.AngleAxis(distance,axis))*
                        Matrix4x4.Translate(-pivot) : Matrix4x4.Translate(axis*distance);
                    var report=UnityMeshContacts.Project(root,t,matrix);
                    if ((bool)report["truncated"]) throw new InvalidOperationException("Narrow the joint collision scan.");
                    foreach (var pair in report["pairs"])
                    {
                        var key=((string)pair["a"],(string)pair["b"]);
                        int hits=pair["possiblyEnclosed"].Type==JTokenType.String ? int.MaxValue : (int)pair["transversePairs"];
                        if (i==0) original[key]=hits;
                        else if (hits>(original.TryGetValue(key,out int baseline)?baseline:0))
                            throw new InvalidOperationException("Joint collision at sample "+i+" between "+key.Item1+" and "+key.Item2);
                    }
                }
            }
            CheckStroke();
            var result=JObject.Parse(UnityEditPreview.Stage(root,new JArray(doc),edit.AffectedTransformCount,
                ()=>{ edit.Apply(); return edit.ChangedCount; },CheckStroke));
            result["samples"]=samples;
            result["worldPosition"]=UnityMeshRegions.Vec(nextPosition);
            return result;
        }
    }
}
