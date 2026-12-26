using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using static SceneReplay.Unity.Editor.UnityVisualReference;

namespace SceneReplay.Unity.Editor
{
    // Each trial is expressed relative to the original selection. Geometry candidates use the same
    // graph expansion, seam projection, UV and face guards as an ordinary geometry edit.
    internal sealed class UnityVisualControls
    {
        private readonly GameObject root;
        private readonly Transform target;
        private readonly Target frame;
        private readonly string id;
        private readonly JObject node;
        private readonly bool lathe, sweep, parameters;
        private readonly string[] paths;
        private readonly float[] values,units;
        private readonly Matrix4x4 parent;
        private readonly Vector3 position,scale;
        internal readonly bool Geometry;
        internal int Count=>Geometry ? paths.Length : 6;

        internal UnityVisualControls(GameObject root,Target frame,JObject request)
        {
            this.root=root;
            this.frame=frame;
            var model=root.GetComponent<UnityShapeModel>();
            if (request["focus"]!=null && (request["focus"].Type!=JTokenType.String ||
                string.IsNullOrWhiteSpace((string)request["focus"])))
                throw new ArgumentException("shape.vision.focus: supply a node id.");
            id=(string)request["focus"];
            target=id==null ? root.transform : UnityModelEdit.Resolve(root,model,id);
            id ??= "unity:"+target.GetInstanceID();
            string strategy=(string)request["strategy"]??"auto";
            if (strategy is not ("auto" or "geometry" or "transform"))
                throw new ArgumentException("shape.vision.strategy: choose auto, geometry or transform.");
            if (target.GetComponentsInChildren<MeshRenderer>().All(r=>!r.enabled))
                throw new ArgumentException("shape.vision.focus: select a visible static surface.");
            parent=target.parent==null ? Matrix4x4.identity : target.parent.localToWorldMatrix;
            position=target.localPosition;
            scale=target.localScale;
            bool explicitGeometry=request["coordinates"]!=null || strategy=="geometry";
            if (strategy=="transform" && explicitGeometry)
                throw new ArgumentException("shape.vision.strategy: coordinates require geometry.");
            if (strategy!="transform" && model!=null)
            {
                var data=model.EnumerateSemantics().FirstOrDefault(p=>p.Key==target).Value;
                if (!string.IsNullOrEmpty(data?.Geometry) && data.ShapeType!=ShapeTypes.Group)
                    node=JObject.Parse(data.Geometry);
            }
            if (node!=null)
            {
                if (request["coordinates"]!=null)
                {
                    if (request["coordinates"] is not JArray entries || entries.Count<1 || entries.Count>4 ||
                        entries.Any(e=>e.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)e)) ||
                        entries.Values<string>().Distinct().Count()!=entries.Count)
                        throw new ArgumentException("shape.vision.coordinates: use 1 to 4 distinct scalar paths.");
                    paths=entries.Values<string>().ToArray();
                }
                else
                {
                    lathe=(string)node["type"]=="lowpoly/lathe-profile";
                    sweep=(string)node["type"]=="lowpoly/profile-sweep" &&
                        target.GetComponent<UnitySurfaceBinding>()?.UsesSweepSamples==true;
                    paths=lathe || sweep ? new[]{lathe?"latheRadius":"tubeRadius"} :
                        new[]{"topWidth","topDepth","bottomWidth","bottomDepth","profileDepth","height","width","depth","radius"}
                            .Where(key=>node["parameters"]?[key]!=null && (float)node["parameters"][key]>0)
                            .Take(4).Select(key=>"/parameters/"+key).ToArray();
                }
                Geometry=paths.Length>0;
            }
            if (!Geometry)
            {
                if (explicitGeometry)
                    throw new ArgumentException("shape.vision.geometry: select editable geometry and specify scalar paths.");
                if (!float.IsFinite(target.localToWorldMatrix.determinant) || target.localToWorldMatrix.determinant==0)
                    throw new ArgumentException("shape.vision.matrix: singular selection.");
                return;
            }

            parameters=paths[0].StartsWith("/parameters/",StringComparison.Ordinal);
            values=new float[Count];
            units=new float[Count];
            if (lathe || sweep) return;
            var library=UnityGeometryEdit.Capability((string)node["type"]);
            for (int i=0;i<Count;i++)
            {
                string path=paths[i];
                if (parameters!=path.StartsWith("/parameters/",StringComparison.Ordinal))
                    throw new ArgumentException("shape.vision.coordinates: choose parameters or coordinates, not both.");
                if (parameters)
                {
                    string key=path.Substring("/parameters/".Length);
                    var field=library.Parameters.FirstOrDefault(p=>p.Name==key);
                    if (field==null || field.WholeNumber || node["parameters"][key]==null)
                        throw new ArgumentException("shape.vision.coordinates: select explicit continuous parameters.");
                    values[i]=(float)node["parameters"][key];
                }
                else values[i]=(float)UnityGeometryEdit.Coordinate(node,path);
                units[i]=Mathf.Abs(values[i]);
                if (units[i]<1e-6f)
                {
                    var filter=target.GetComponent<MeshFilter>();
                    if (filter==null || filter.sharedMesh==null)
                        throw new ArgumentException("shape.vision.coordinates: cannot establish a local unit.");
                    units[i]=filter.sharedMesh.bounds.extents.magnitude;
                }
            }
        }

        private UnityGeometryEdit.Plan GeometryPlan(float[] delta,JArray changes)
        {
            var edit=new JObject { ["nodeId"]=id };
            if (lathe || sweep)
            {
                var profile=(JArray)node["profile"].DeepClone();
                foreach (var point in profile)
                {
                    point["x"]=(float)point["x"]*(1+delta[0]);
                    if (sweep) point["y"]=(float)point["y"]*(1+delta[0]);
                }
                edit["profile"]=profile;
            }
            else
            {
                var fields=new JObject();
                for (int i=0;i<Count;i++)
                {
                    string key=parameters ? paths[i].Substring("/parameters/".Length) : paths[i];
                    fields[key]=values[i]+units[i]*delta[i];
                }
                edit[parameters?"parameters":"coordinates"]=fields;
            }
            return new UnityGeometryEdit.Plan(root,new JArray(edit),changes);
        }

        // Solve from measured orthographic extents when fitting an axis-aligned root. General
        // rotations and a nested focus use the iterative solver instead of mistaking AABBs for local axes.
        internal float[] Estimate(Bounds source)
        {
            if (Geometry || target!=root.transform) return null;
            var x=target.localToWorldMatrix;
            var seed=new float[6];
            for (int i=0;i<3;i++)
            {
                Vector3 axis=x.GetColumn(i);
                int k=Mathf.Abs(axis.normalized.x)>0.99999f ? 0 : Mathf.Abs(axis.normalized.y)>0.99999f ? 1 :
                    Mathf.Abs(axis.normalized.z)>0.99999f ? 2 : -1;
                if (k<0 || source.size[k]<=0) return null;
                seed[i]=Mathf.Clamp((float)frame.Constraints["size"][k]/source.size[k]-1,-0.5f,0.5f);
            }
            var center=Motion(seed).MultiplyPoint3x4(source.center);
            for (int i=0;i<3;i++)
                seed[i+3]=Mathf.Clamp(((float)frame.Constraints["center"][i]-center[i])*2/frame.Span,-0.5f,0.5f);
            return seed;
        }

        private Vector3 Position(float[] delta)=>position+
            parent.inverse.MultiplyVector(new Vector3(delta[3],delta[4],delta[5])*(frame.Span*0.5f));

        private Vector3 Scale(float[] delta)=>Vector3.Scale(scale,Vector3.one+new Vector3(delta[0],delta[1],delta[2]));

        private Matrix4x4 Motion(float[] delta)=>parent*
            Matrix4x4.TRS(Position(delta),target.localRotation,Scale(delta))*target.worldToLocalMatrix;

        internal UnityReviewRender Render(float[] delta)
        {
            if (Geometry) return GeometryPlan(delta,new JArray()).ProjectedRender(root,Size);
            var motion=Motion(delta);
            if (!float.IsFinite(motion.determinant) || motion.determinant<=0)
                throw new ArgumentException("shape.vision.matrix: invalid transform candidate.");
            return new UnityReviewRender(root,Size,true,moveRoot:target,motion:motion);
        }

        internal Action Stage(float[] delta,JArray changes)
        {
            if (Geometry)
            {
                var plan=GeometryPlan(delta,changes);
                return ()=>{ plan.Check(); plan.Write(); };
            }
            Vector3 newPosition=Position(delta),newScale=Scale(delta);
            changes.Add(new JObject { ["nodeId"]=id,["before"]=new JObject {
                ["position"]=Vec(position),["scale"]=Vec(scale) },
                ["after"]=new JObject { ["position"]=Vec(newPosition),["scale"]=Vec(newScale) } });
            return ()=>
            {
                Undo.RecordObject(target,"Match reference silhouettes");
                target.localPosition=newPosition;
                target.localScale=newScale;
                PrefabUtility.RecordPrefabInstancePropertyModifications(target);
            };
        }

        internal JObject Describe(float[] delta)
        {
            if (!Geometry) return new JObject { ["localPosition"]=Vec(Position(delta)), ["localScale"]=Vec(Scale(delta)) };
            var result=new JObject();
            for (int i=0;i<Count;i++) result[paths[i]]=lathe || sweep ? 1+delta[i] : values[i]+units[i]*delta[i];
            return result;
        }
    }
}
