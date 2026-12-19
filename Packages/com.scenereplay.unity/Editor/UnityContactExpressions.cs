using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    // A contact describes a difference between centers. Both dimensions participate when
    // a panel and its support resize in the same transaction.
    internal static class UnityContactExpressions
    {
        internal static (float a,float b,float offset) Coefficients(JToken link,int axis)
        {
            string dim = "xyz"[axis].ToString();
            if ((string)link["axis"]==dim) return (0.5f,0.5f,(float?)link["gap"]??0);
            var alignment = link["align"]?[dim];
            if (alignment==null) return (0,0,(float)link["offset"][axis]);
            float ratio = alignment.Type==JTokenType.String ? (string)alignment switch
            {
                "min"=>-1, "max"=>1, "center"=>0,
                _=>throw new ArgumentException("Expected min, center or max alignment.")
            } : alignment.Type is JTokenType.Float or JTokenType.Integer ? (float)alignment : float.NaN;
            if (!float.IsFinite(ratio) || Mathf.Abs(ratio)>1)
                throw new ArgumentException("Expected fractional alignment in [-1,1].");
            return (ratio/2,-ratio/2,0);
        }

        internal static JArray Describe(JObject assembly)
        {
            var rows = new JArray();
            foreach (var edge in assembly["links"])
            {
                string a=(string)edge["a"], b=(string)edge["b"];
                for (int i=0;i<3;i++)
                {
                    var (left,right,offset) = Coefficients(edge,i);
                    var axis = "xyz"[i];
                    rows.Add(new JObject { ["to"]=b+"/center."+axis, ["offset"]=offset,
                        ["terms"]=new JObject { [a+"/center."+axis]=1,
                            [a+"/size."+axis]=left, [b+"/size."+axis]=right } });
                }
            }
            return rows;
        }

        // Resolve cap dimensions in world axes, including axis swaps, negative and non-unit scales.
        private static Dictionary<int,(string key,float scale,float length)> Cap(UnityShapeModel model,
            string id,int normal,int sign)
        {
            if (!model.TryGetTransform(id,out var t) || !t.TryGetComponent<MeshFilter>(out _)) return null;
            var meta = model.EnumerateSemantics().FirstOrDefault(p=>p.Key==t).Value;
            if (meta?.ShapeType!="lowpoly/frustum" || meta.SourceId!=id) return null;
            var m=t.localToWorldMatrix;
            var axes=new int[3];
            for (int i=0;i<3;i++)
            {
                var vector=(Vector3)m.GetColumn(i);
                axes[i]=Array.FindIndex(new[]{0,1,2},j=>Mathf.Abs(vector.normalized[j])>0.999999f);
                if (axes[i]<0) return null;
            }
            if (axes.Distinct().Count()!=3 || axes[1]!=normal) return null;
            string face=m[normal,1]*sign>0 ? "top" : "bottom";
            var values=JObject.Parse(meta.Geometry)["parameters"];
            var catalog=UnityGeometryEdit.Capability(meta.ShapeType).Parameters;
            var cap=new Dictionary<int,(string,float,float)>();
            foreach (int local in new[]{0,2})
            {
                string name=face+(local==0?"Width":"Depth");
                float value=(float?)values?[name] ?? catalog.Single(p=>p.Name==name).DefaultValue;
                float scale=Mathf.Abs(m[axes[local],local]);
                cap[axes[local]]=(id+"/"+name,scale,scale*value);
            }
            return cap;
        }

        internal static void Propose(UnityShapeModel model,JObject assembly,HashSet<string> occupied,
            JArray links,JArray evidence)
        {
            if (model.IsImported) return;
            var candidates=new List<(string from,string to,float scale,string axis)>();
            foreach (var edge in assembly["links"])
            {
                int axis="xyz".IndexOf((string)edge["axis"],StringComparison.Ordinal);
                if (edge["offset"].Any(x=>Mathf.Abs((float)x)>0.0001f)) continue;
                var a=Cap(model,(string)edge["a"],axis,1);
                var b=Cap(model,(string)edge["b"],axis,-1);
                if (a==null || b==null || a.Any(p=>Mathf.Abs(p.Value.length-b[p.Key].length)>1e-5f*p.Value.length)) continue;
                foreach (var p in a)
                    candidates.Add((p.Value.key,b[p.Key].key,p.Value.scale/b[p.Key].scale,"xyz"[p.Key].ToString()));
            }
            var used = links.SelectMany(r=>new[]{(string)r["from"],(string)r["to"]}).ToHashSet();
            foreach (var group in candidates.GroupBy(c=>c.to).Where(g=>g.Count()==1))
            {
                var c=group.First();
                if (occupied.Contains(c.from) || occupied.Contains(c.to) || used.Contains(c.to) || used.Contains(c.from)) continue;
                links.Add(new JObject { ["from"]=c.from, ["to"]=c.to, ["scale"]=c.scale });
                evidence.Add(new JObject { ["target"]=c.to, ["axis"]=c.axis,
                    ["reason"]="coincident aligned caps with matching world spans", ["scale"]=c.scale });
            }
        }
    }
}
