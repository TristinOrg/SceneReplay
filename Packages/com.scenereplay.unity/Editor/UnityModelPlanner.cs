using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Resolve bounded bilingual editing requests against the actual merged mesh.</summary>
    public static class UnityModelPlanner
    {
        /// <summary>Return an inspectable plan and single-use preview. Never apply automatically.</summary>
        public static JObject Plan(GameObject root, string text, string focus = null)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 256) throw new ArgumentException("Supply one short instruction.");
            string prompt = Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", "");
            const string part = @"(?<part>r[0-9]+|椅面|座面|靠背|桌面|椅腿|桌腿|seat|backrest|tabletop|leg)";
            var move = Regex.Match(prompt, @"^(?:move|把|将)?" + part +
                @"(?:向)?(?<dir>上|下|左|右|up|down|left|right)(?:移动|移)?(?<value>[0-9]+(?:\.[0-9]+)?)(?<unit>厘米|毫米|米|cm|mm|m)$");
            var scale = Regex.Match(prompt, @"^(?:scale|把|将)?" + part +
                @"(?<axis>加宽|加高|加深|wider|taller|deeper)(?<value>[0-9]+(?:\.[0-9]+)?)%$");
            var match = move.Success ? move : scale;
            if (!match.Success) throw new ArgumentException("Expected e.g. move seat up 5cm or 把靠背加宽10%.");
            string key = match.Groups["part"].Value;
            string target = key switch
            {
                "椅面" or "座面" or "seat" => "furniture.seat",
                "靠背" or "backrest" => "furniture.back",
                "桌面" or "tabletop" => "furniture.top",
                "椅腿" or "桌腿" or "leg" => "furniture.leg",
                _ => key
            };
            var scan = new UnityMeshRegions(root, focus);
            var matches = scan.Parts.Where(p => p.Id == target || p.Role == target).ToArray();
            if (matches.Length != 1)
                throw new ArgumentException("Need one target. Matching region IDs: " + string.Join(",",matches.Select(p => p.Id)));
            float value = float.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture);
            if (!float.IsFinite(value) || value <= 0) throw new ArgumentException("Expected a positive finite amount.");
            var edit = new JObject { ["region"] = matches[0].Id };
            if (focus != null) edit["focus"] = focus;
            if (move.Success)
            {
                float units = match.Groups["unit"].Value switch
                {
                    "cm" or "厘米" => 0.01f, "mm" or "毫米" => 0.001f, _ => 1f
                };
                var direction = match.Groups["dir"].Value switch
                {
                    "上" or "up" => Vector3.up, "下" or "down" => Vector3.down,
                    "左" or "left" => Vector3.left, _ => Vector3.right
                };
                edit["translate"] = UnityMeshRegions.Vec(direction * (value * units));
            }
            else
            {
                int axis = match.Groups["axis"].Value switch
                {
                    "加宽" or "wider" => 0, "加高" or "taller" => 1, _ => 2
                };
                var factor = Vector3.one;
                factor[axis] += value/100;
                edit["scale"] = UnityMeshRegions.Vec(factor);
            }
            var result = UnityRegionEdit.Preview(root, edit.ToString());
            result["edit"] = edit;
            result["evidence"] = matches[0].Evidence;
            result["steps"] = new JArray("scene-regions","scene-vertices","scene-apply","scene-review");
            return result;
        }
    }
}
