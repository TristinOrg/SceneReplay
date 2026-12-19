using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Persist one original character or an edited instance without replacing any source asset.</summary>
    public static class UnityCharacterAssets
    {
        public static JObject Run(GameObject selected,JObject request)
        {
            string action=(string)request["action"];
            bool save=action=="save", design=action=="design";
            if (EditorApplication.isPlayingOrWillChangePlaymode || (!save && !design && action!="create"))
                throw new ArgumentException("shape.character.asset: use design, create or save in Edit Mode.");
            UnityCharacterAgent.Fields(request,"options","review");
            if (request["options"]!=null && (save || request["options"] is not JObject))
                throw new ArgumentException("shape.character.options: use a generation options object when creating.");
            if (save) UnityModelEdit.RequireScene(selected);
            var root=save?selected:UnityCharacterBuilder.Create((JObject)request["options"]);
            string folder=null;
            try
            {
                var info=UnityCharacterAgent.Inspect(root);
                if (!(bool)info["skin"]["valid"] || !info["skin"]["skins"].Any())
                    throw new ArgumentException("shape.character.asset: a valid skinned model is required.");
                var response=new JObject { ["mode"]="character",["action"]=action,["analysis"]=info,
                    ["accepted"]=true,["applied"]=false };
                if ((bool?)request["review"]==true) response["review"]=UnityVisualReview.Snapshot(root);
                if (design) return response;
                var skins=root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                var objects=skins.Select(s=>(Object)s.sharedMesh)
                    .Concat(skins.SelectMany(s=>s.sharedMaterials))
                    .Concat(root.GetComponentsInChildren<Animator>(true).Select(a=>(Object)a.avatar))
                    .Where(o=>o!=null && !EditorUtility.IsPersistent(o)).Distinct().ToArray();
                if (save && objects.Length>0)
                    throw new ArgumentException("shape.character.asset: persist transient skin, material and avatar resources before saving.");
                if (save && PrefabUtility.IsPartOfPrefabInstance(root) && !PrefabUtility.IsOutermostPrefabInstanceRoot(root))
                    throw new ArgumentException("shape.character.asset: select the outermost prefab instance.");
                // One dedicated, uniquely created folder makes rollback independent of user files.
                var guid=AssetDatabase.CreateFolder("Assets","SceneReplayCharacter");
                if (string.IsNullOrEmpty(guid)) throw new InvalidOperationException("Could not create a character folder.");
                folder=AssetDatabase.GUIDToAssetPath(guid);
                if (objects.Length!=0)
                {
                    string data=folder+"/Resources.asset";
                    AssetDatabase.CreateAsset(objects[0],data);
                    foreach (var resource in objects.Skip(1)) AssetDatabase.AddObjectToAsset(resource,data);
                    AssetDatabase.SaveAssetIfDirty(objects[0]);
                    AssetDatabase.ImportAsset(data,ImportAssetOptions.ForceSynchronousImport);
                }
                string path=folder+"/Character.prefab";
                var prefab=PrefabUtility.SaveAsPrefabAsset(root,path,out bool saved);
                if (!saved || prefab==null)
                    throw new InvalidOperationException("shape.character.asset: prefab creation failed.");
                var check=prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (check.Length!=skins.Length || check.Any(r=>r.sharedMesh==null || !EditorUtility.IsPersistent(r.sharedMesh)) ||
                    !(bool)UnityCharacterSkin.Analyze(prefab,false)["valid"])
                    throw new InvalidOperationException("shape.character.asset: incomplete saved skin.");
                response["prefab"]=path;
                response["applied"]=true;
                if (!save)
                {
                    UnityModelEdit.Commit(()=>
                    {
                        var instance=(GameObject)PrefabUtility.InstantiatePrefab(prefab);
                        Undo.RegisterCreatedObjectUndo(instance,"Create SceneReplay character");
                        var avatar=instance.GetComponent<Animator>()?.avatar;
                        if (avatar==null || !avatar.isValid || !avatar.isHuman)
                            throw new InvalidOperationException("shape.character.asset: invalid saved humanoid avatar.");
                        response["analysis"]=UnityCharacterAgent.Inspect(instance);
                        Selection.activeGameObject=instance;
                    });
                }
                return response;
            }
            catch
            {
                if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
                throw;
            }
            finally
            {
                if (!save) UnityCharacterBuilder.Dispose(root);
            }
        }
    }
}
