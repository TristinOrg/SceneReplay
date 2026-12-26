using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static SceneReplay.Unity.Editor.UnityMeshEdit;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Edit UV coordinates and per-slot albedo on private copies, preserving shared source assets.</summary>
    public static class UnitySurfaceStyle
    {
        internal const string StyleTag="SceneReplayStyled";

        private static int Index(JToken token,int max)
        {
            if (token?.Type!=JTokenType.Integer || (double)token<0 || (double)token>max)
                throw new ArgumentException("shape.style.index: expected an existing slot or channel.");
            return (int)token;
        }

        private static Vector2 Pair(JToken token,Vector2 fallback)
        {
            if (token==null) return fallback;
            if (token is not JArray a || a.Count!=2)
                throw new ArgumentException("shape.style.vector: expected two coordinates.");
            return new Vector2(Number(a[0],-1e4f,1e4f),Number(a[1],-1e4f,1e4f));
        }

        private static Vector2 Scale(JToken token)
        {
            var s=Pair(token,Vector2.one);
            if (Mathf.Abs(s.x)<1e-5f || Mathf.Abs(s.y)<1e-5f)
                throw new ArgumentException("shape.style.scale: UV axes cannot collapse.");
            return s;
        }

        private static Action<Mesh> PrepareUV(Target target,JObject uv,int? slot,JObject report)
        {
            Fields(uv,"channel","scale","offset","rotation","pivot");
            int channel=uv["channel"]==null?0:Index(uv["channel"],7);
            var mesh=target.Mesh;
            var attribute=(VertexAttribute)((int)VertexAttribute.TexCoord0+channel);
            if (!mesh.HasVertexAttribute(attribute) || mesh.GetVertexAttributeDimension(attribute)<2)
                throw new ArgumentException("shape.style.channel: need an existing 2D, 3D or 4D UV set.");
            var renderer=target.Filter.GetComponent<MeshRenderer>();
            if (channel==1 && renderer!=null && renderer.lightmapIndex>=0 && renderer.lightmapIndex<65534)
                throw new ArgumentException("shape.style.lightmap: baked lightmap UVs must remain unchanged.");
            var scale=Scale(uv["scale"]);
            var offset=Pair(uv["offset"],Vector2.zero);
            var pivot=Pair(uv["pivot"],Vector2.one*0.5f);
            float radians=uv["rotation"]==null?0:Number(uv["rotation"],-360,360)*Mathf.Deg2Rad;
            float c=Mathf.Cos(radians),s=Mathf.Sin(radians);
            var points=new List<Vector4>();
            mesh.GetUVs(channel,points);
            var affected=new HashSet<int>();
            if (slot.HasValue)
            {
                affected.UnionWith(mesh.GetTriangles(slot.Value));
                for (int k=0;k<mesh.subMeshCount;k++)
                    if (slot.Value!=k && affected.Overlaps(mesh.GetTriangles(k)))
                        throw new ArgumentException("shape.style.seam: another slot shares draw vertices. Omit slot or split the seam.");
            }
            int changed=0;
            for (int i=0;i<points.Count;i++)
            {
                if (slot.HasValue && !affected.Contains(i)) continue;
                var p=points[i];
                var v=Vector2.Scale(new Vector2(p.x,p.y)-pivot,scale);
                var q=new Vector2(v.x*c-v.y*s,v.x*s+v.y*c)+pivot+offset;
                if (!float.IsFinite(q.sqrMagnitude)) throw new ArgumentException("shape.style.uv: invalid coordinates.");
                if (p.x!=q.x || p.y!=q.y) changed++;
                points[i]=new Vector4(q.x,q.y,p.z,p.w);
            }
            if (changed==0) throw new ArgumentException("shape.style.empty: UV operation has no effect.");
            report["channel"]=channel;
            report["changedUVs"]=changed;
            int dimension=mesh.GetVertexAttributeDimension(attribute);
            return copy=>
            {
                if (dimension==2) copy.SetUVs(channel,points.Select(v=>(Vector2)v).ToList());
                else if (dimension==3) copy.SetUVs(channel,points.Select(v=>(Vector3)v).ToList());
                else copy.SetUVs(channel,points);
                if (channel==0 && copy.tangents.Length>0 && copy.normals.Length>0) copy.RecalculateTangents();
            };
        }

        private static string Property(Material material,params string[] names)=>
            names.FirstOrDefault(k=>material.HasProperty(k)) ??
                throw new ArgumentException("shape.style.shader: shader lacks a supported albedo property.");

        private static Action PrepareStyle(Target target,JObject request,int slot,JObject report)
        {
            var renderer=target.Filter.GetComponent<MeshRenderer>();
            if (renderer==null || renderer.HasPropertyBlock())
                throw new ArgumentException("shape.style.renderer: select a renderer without overriding property blocks.");
            var materials=renderer.sharedMaterials;
            if (slot>=materials.Length || materials[slot]==null)
                throw new ArgumentException("shape.style.slot: material missing.");
            var source=materials[slot];
            string tint=null,map=null;
            Color color=default;
            bool changed=false;
            if (request["color"]!=null)
            {
                tint=Property(source,"_BaseColor","_Color");
                if (request["color"].Type!=JTokenType.String || (string)request["color"] is not {Length:7} text ||
                    text[0]!='#' || !ColorUtility.TryParseHtmlString(text,out color))
                    throw new ArgumentException("shape.style.color: use #RRGGBB.");
                var prior=source.GetColor(tint);
                color.a=prior.a;
                changed=color!=prior;
                report["previousColor"]="#"+ColorUtility.ToHtmlStringRGB(prior);
                report["color"]="#"+ColorUtility.ToHtmlStringRGB(color);
            }
            Texture texture=null;
            Vector2 tiling=default,offset=default;
            if (request["texture"]!=null)
            {
                var options=request["texture"] as JObject;
                Fields(options,"fromSlot","tiling","offset");
                map=Property(source,"_BaseMap","_BaseColorMap","_MainTex");
                texture=source.GetTexture(map);
                if (options["fromSlot"]!=null)
                {
                    int k=Index(options["fromSlot"],materials.Length-1);
                    var donor=materials[k];
                    if (donor==null) throw new ArgumentException("shape.style.texture: missing donor material.");
                    texture=donor.GetTexture(Property(donor,"_BaseMap","_BaseColorMap","_MainTex"));
                }
                if (texture is not Texture2D) throw new ArgumentException("shape.style.texture: select an existing 2D texture.");
                tiling=options["tiling"]==null ? source.GetTextureScale(map) : Scale(options["tiling"]);
                offset=Pair(options["offset"],source.GetTextureOffset(map));
                changed |= texture!=source.GetTexture(map) || tiling!=source.GetTextureScale(map) || offset!=source.GetTextureOffset(map);
                report["texture"]=texture.name;
                report["tiling"]=new JArray(tiling.x,tiling.y);
                report["offset"]=new JArray(offset.x,offset.y);
            }
            if (!changed) throw new ArgumentException("shape.style.empty: material operation has no effect.");
            report["materialSlot"]=slot;
            return ()=>
            {
                var copy=new Material(source) { name=source.name+" Styled",hideFlags=HideFlags.None };
                Undo.RegisterCreatedObjectUndo(copy,"Create styled material");
                copy.SetOverrideTag(StyleTag,"1");
                if (tint!=null) copy.SetColor(tint,color);
                if (map!=null)
                {
                    copy.SetTexture(map,texture);
                    copy.SetTextureScale(map,tiling);
                    copy.SetTextureOffset(map,offset);
                }
                materials[slot]=copy;
                Undo.RegisterCompleteObjectUndo(renderer,"Assign styled material");
                renderer.sharedMaterials=materials;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            };
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityEditPreview.Clear();
            Fields(request,"focus","slot","color","uv","texture");
            var target=new Target(root,request["focus"]);
            var report=new JObject();
            int? slot=request["slot"]==null ? null : Index(request["slot"],target.Mesh.subMeshCount-1);
            var uv=request["uv"]==null ? null : PrepareUV(target,request["uv"] as JObject,slot,report);
            var style=request["color"]==null && request["texture"]==null ? null :
                PrepareStyle(target,request,slot??0,report);
            if (uv==null && style==null) throw new ArgumentException("shape.style.empty: choose uv, color or texture.");
            return target.Stage(report,uv,style);
        }
    }
}
