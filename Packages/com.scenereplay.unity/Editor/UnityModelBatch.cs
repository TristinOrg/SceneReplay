using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Evaluate one recipe independently for each selected static root. Defaults to trial only.</summary>
    public static class UnityModelBatch
    {
        public static JObject Run(GameObject[] roots,JObject request)
        {
            if (roots==null || roots.Length is <1 or >16 || roots.Any(r=>r==null) ||
                roots.Distinct().Count()!=roots.Length ||
                roots.Any(a=>roots.Any(b=>a!=b && a.transform.IsChildOf(b.transform))))
                throw new ArgumentException("Select 1 to 16 distinct, disjoint model roots.");
            if ((string)request["mode"]!="batch" || request["recipe"] is not JObject ||
                request.Properties().Any(p=>p.Name is not ("mode" or "recipe" or "commit" or "atomic")) ||
                request["atomic"]!=null && request["atomic"].Type!=JTokenType.Boolean ||
                request["commit"]!=null && request["commit"].Type!=JTokenType.Boolean)
                throw new ArgumentException("Expected mode batch, recipe and optional commit.");
            var edit=UnityModelRecipe.Expand(new JObject { ["mode"]="edit", ["recipe"]=request["recipe"] });
            bool commit=(bool?)request["commit"]==true;
            var previous=Selection.objects;
            bool atomic=(bool?)request["atomic"]==true;
            bool keep=false;
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            int success=0;
            var rows=new JArray();
            try
            {
                foreach (var root in roots)
                {
                    var row=new JObject { ["source"]=root.name, ["instance"]=root.GetInstanceID(),
                        ["accepted"]=false,["applied"]=false };
                    rows.Add(row);
                    try
                    {
                        var result=UnityModelAgent.Execute(root,edit,!commit,false);
                        foreach (string key in new[]{"accepted","applied","reason","selected","score","validation","route","editViews"})
                            if (result[key]!=null) row[key]=result[key];
                        if (!(bool)result["accepted"])
                        {
                            row["attempts"]=result["attempts"];
                            continue;
                        }
                        success++;
                        if (commit) row["output"]=Selection.activeGameObject.GetInstanceID();
                    }
                    catch (Exception error) when (error is ArgumentException or InvalidOperationException or
                        ShapeValidationException or UnityShapeGenerationException or UnityException)
                    {
                        row["reason"]=error.Message;
                    }
                }
                bool accepted=success>0 && (!atomic || success==roots.Length);
                keep=commit && accepted;
                if (!keep)
                    foreach (JObject item in rows)
                    {
                        item.Remove("output");
                        item["applied"]=false;
                    }
                return new JObject { ["mode"]="batch",["accepted"]=accepted,["complete"]=success==roots.Length,
                    ["applied"]=keep,["committed"]=keep?success:0,["atomic"]=atomic,
                    ["passed"]=success,["failed"]=roots.Length-success,["items"]=rows };
            }
            finally
            {
                if (keep)
                {
                    // Restoring a multi-selection can itself create an Undo record.
                    Selection.objects=previous;
                    Undo.FlushUndoRecordObjects();
                    Undo.SetCurrentGroupName("SceneReplay modeling batch");
                    Undo.CollapseUndoOperations(group);
                }
                else
                {
                    Undo.RevertAllDownToGroup(group);
                    if (!Selection.objects.SequenceEqual(previous)) Selection.objects=previous;
                }
                Undo.IncrementCurrentGroup();
            }
        }
    }
}
