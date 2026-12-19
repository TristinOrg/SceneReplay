using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace SceneReplay.Unity.Editor
{
    // Parse the entire request first. An unrecognized clause must never leave a partial edit.
    internal static class UnityModelLanguage
    {
        private const string Number = @"(?<value>[0-9]+(?:\.[0-9]+)?)";
        private const string Unit = @"(?<unit>cm|mm|m|厘米|毫米|米|%)";
        private const string Target = @"(?<target>#[a-z0-9_./:-]+?|@[a-z0-9_.-]+?|椅子|座面|椅面|桌面|靠背|墙体?|地板|横梁|立柱|法兰|转轴|chair|seat|tabletop|backrest|floor|wall|column|beam|shaft|flange)";
        private const string Prefix = @"^(?:请|please)?(?:帮我)?(?:把|将|scale|set|make|resize)?(?:这张|这个|the)?";
        private const string Change = @"(?<action>加宽|增宽|缩窄|变窄|加深|变浅|加高|增高|降低|wider|narrower|deeper|shallower|taller|shorter)";
        private const string Dimension = @"(?<dim>宽度?|高度?|深度?|width|height|depth)";
        private static Match Parse(string text,string pattern) => Regex.Match(text,pattern,
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

        private static string Selector(string token) => token[0] switch
        {
            '#' => token, '@' => token.Substring(1),
            _=>token.ToLowerInvariant() switch
            {
                "椅子" or "chair" or "seat" or "座面" or "椅面"=>"furniture.seat",
                "桌面" or "tabletop"=>"furniture.top", "靠背" or "backrest"=>"furniture.back",
                "地板" or "floor"=>"building.floor", "墙体" or "墙" or "wall"=>"building.wall",
                "立柱" or "column"=>"building.column", "横梁" or "beam"=>"building.beam",
                "法兰" or "flange"=>"mechanical.flange", "转轴" or "shaft"=>"mechanical.shaft",
                _=>throw new ArgumentException("Unknown part.")
            }
        };

        private static JObject Relative(string item)
        {
            string other=Target.Replace("<target>","<other>");
            var match=Parse(item,Prefix+Target+@"(?:的)?"+Dimension+@"(?:设为|改为|设置为|to)"+other+@"的"+Number+@"%$");
            if (!match.Success) match=Parse(item,Prefix+Target+Dimension+@"to"+Number+@"%of(?:the)?"+other+"$");
            bool ratio=match.Success;
            if (!ratio)
            {
                match=Parse(item,Prefix+Target+@"(?:与|和|相对)"+other+@"(?<side>靠左|靠右|左|右|水平居中|左右居中|前|后)(?:对齐)?$");
                if (!match.Success) match=Parse(item,@"^align(?:the)?"+Target+@"(?<side>left|right|center|front|back)with(?:the)?"+other+"$");
            }
            if (!match.Success) return null;
            string target=Selector(match.Groups["target"].Value);
            string reference=Selector(match.Groups["other"].Value);
            if (target==reference) throw new ArgumentException("Expected different parts.");
            if (ratio)
            {
                float fraction=Value(match)/100;
                if (fraction<=0 || fraction>10) throw new ArgumentException("Invalid dimension ratio.");
                string dim=match.Groups["dim"].Value.ToLowerInvariant();
                var resize=new JObject { ["reference"]=reference, ["ratio"]=fraction,
                    ["axis"]=dim is "height" or "高" or "高度"?1:dim is "depth" or "深" or "深度"?2:0 };
                if (target[0]=='#') resize["nodeId"]=target.Substring(1);
                else resize["role"]=target;
                return new JObject { ["resize"]=resize };
            }
            string side=match.Groups["side"].Value.ToLowerInvariant();
            string align=side switch
            {
                "left" or "靠左" or "左" or "front" or "前"=>"min",
                "right" or "靠右" or "右" or "back" or "后"=>"max",
                _=>"center"
            };
            return new JObject { ["align"]=new JObject { ["target"]=target, ["reference"]=reference,
                ["axis"]=side is "front" or "back" or "前" or "后"?"z":"x", ["edge"]=align } };
        }

        internal static JArray Compile(string instruction)
        {
            if (string.IsNullOrWhiteSpace(instruction) || instruction.Length>768)
                throw new ArgumentException("Supply a modeling instruction up to 768 characters.");
            string text = instruction.Trim().TrimEnd('。','.');
            var clauses=Regex.Split(text,@"\s*(?:[,，;；。\n]+|然后|接着|并且|再把|再将|\b(?:and\s+then|then|and)\b)\s*",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            var steps=new JArray();
            bool keepLegs=false, link=false;
            foreach (var clause in clauses)
            {
                var item=Regex.Replace(clause,@"\s+","");
                if (item.Length==0) continue;
                if (steps.Count==0 && !link &&
                    (item=="自动关联" || item.Equals("autolink",StringComparison.OrdinalIgnoreCase)))
                {
                    link=true;
                    continue;
                }
                if (item is "保持腿部比例" or "保持椅腿尺寸" || item.Equals("keeplegsize",StringComparison.OrdinalIgnoreCase))
                {
                    keepLegs=true;
                    continue;
                }
                if (steps.Count>=6) throw new ArgumentException("At most six modeling actions.");
                var relative=Relative(item);
                if (relative!=null) { steps.Add(relative); continue; }
                var parameter=Parse(item,Prefix+@"#(?<id>[a-z0-9_./:-]+?)(?:的|:)(?<param>[a-z][a-z0-9_]*?|/profile/[0-9]+/[xy])(?:设为|改为|=|to)(?<value>-?[0-9]+(?:\.[0-9]+)?)$");
                if (parameter.Success)
                {
                    string key=parameter.Groups["param"].Value;
                    var edit=new JObject { ["nodeId"]=parameter.Groups["id"].Value,
                        [key[0]=='/'?"coordinates":"parameters"]=new JObject { [key]=Value(parameter) } };
                    steps.Add(new JObject { ["geometry"]=new JObject { ["edits"]=new JArray(edit) } });
                    continue;
                }
                var match=Parse(item,Prefix+Target+Change+@"(?:by)?"+Number+Unit+"$");
                if (!match.Success) match=Parse(item,Prefix+Target+Number+Unit+Change+"$");
                if (!match.Success) match=Parse(item,Prefix+Target+@"(?:的)?"+Dimension+@"(?:设置为|调整为|改为|设为|调到|to|=)"+Number+Unit+"$");
                if (!match.Success) throw new ArgumentException($"Unsupported modeling clause {steps.Count+1}: {clause}");
                string target=match.Groups["target"].Value;
                string action=(match.Groups["action"].Value+match.Groups["dim"].Value).ToLowerInvariant();
                int axis=action switch
                {
                    "加高" or "增高" or "降低" or "taller" or "shorter" or "height" or "高" or "高度"=>1,
                    "加深" or "变浅" or "deeper" or "shallower" or "depth" or "深" or "深度"=>2,
                    _=>0
                };
                bool chair=target.ToLowerInvariant() is "椅子" or "chair";
                if (chair && axis==1) throw new ArgumentException("Specify seat or backrest height.");
                var request=new JObject { ["axis"]=axis, ["includeBack"]=chair && axis==0 };
                if (target[0]=='#') request["nodeId"]=target.Substring(1);
                else request["role"]=Selector(target);
                float value=Value(match);
                if (value<=0) throw new ArgumentException("Expected a positive amount.");
                if (action is "缩窄" or "变窄" or "变浅" or "降低" or "narrower" or "shallower" or "shorter")
                    value=-value;
                string unit=match.Groups["unit"].Value.ToLowerInvariant();
                bool absolute=match.Groups["dim"].Success;
                if (unit=="%")
                {
                    if (absolute || OutsidePercentRange(value)) throw new ArgumentException("Use relative changes of 0.1–50%.");
                    request["factor"]=1+value/100;
                }
                else request[absolute?"length":"delta"]=value/(unit switch { "mm" or "毫米"=>1000, "cm" or "厘米"=>100, _=>1 });
                steps.Add(new JObject { ["resize"]=request });
            }
            if (steps.Count==0 || keepLegs && steps.Any(s=>(string)s["resize"]?["role"] is not
                ("furniture.top" or "furniture.back" or "furniture.seat")))
                throw new ArgumentException("Expected compatible actions for the requested constraints.");
            if (link)
            {
                if (steps[0]["geometry"]==null) throw new ArgumentException("Start auto-linking with a parameter edit.");
                steps.AddFirst(new JObject { ["inferLinks"]=true });
            }
            return steps;
        }

        private static bool OutsidePercentRange(float value) => Math.Abs(value)<0.1f || Math.Abs(value)>50;

        private static float Value(Match match)
        {
            if (!float.TryParse(match.Groups["value"].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)
                || !float.IsFinite(n)) throw new ArgumentException("Expected a finite number.");
            return n;
        }
    }
}
