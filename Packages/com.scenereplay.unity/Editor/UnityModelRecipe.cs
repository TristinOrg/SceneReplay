using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Portable modeling intent. Selection identities, continuation tokens and preview data stay local.</summary>
    internal static class UnityModelRecipe
    {
        internal static JObject Export(JObject request)
        {
            var recipe=new JObject { ["version"]=1 };
            foreach (var field in request.Properties())
                if (field.Name is "instruction" or "goal" or "minSilhouetteIoU" or "checks")
                    recipe[field.Name]=field.Value.DeepClone();
            return recipe;
        }

        internal static JObject Expand(JObject request)
        {
            if (request["recipe"]==null) return request;
            if (request["recipe"] is not JObject recipe ||
                request.Properties().Any(p=>p.Name is not ("mode" or "recipe" or "review")) ||
                (string)request["mode"] is not ("edit" or "preview") ||
                recipe["version"]?.Type!=JTokenType.Integer || (long)recipe["version"]!=1 ||
                recipe.Properties().Any(p=>p.Name is not ("version" or "instruction" or "goal" or "minSilhouetteIoU" or "checks")))
                throw new ArgumentException("Expected an unmodified version 1 recipe with mode edit or preview.");
            var result=(JObject)recipe.DeepClone();
            result.Remove("version");
            result["mode"]=request["mode"];
            if (request["review"]!=null) result["review"]=request["review"];
            return result;
        }
    }
}
