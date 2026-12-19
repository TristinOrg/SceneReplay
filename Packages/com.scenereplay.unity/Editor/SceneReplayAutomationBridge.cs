using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using UnityEditor;

namespace SceneReplay.Unity.Editor
{
    /// <summary>
    /// Executes file-based automation requests through the real SceneReplay C# implementation.
    /// </summary>
    public static class SceneReplayAutomationBridge
    {
        private const string RequestPath = "Library/SceneReplayAutomation/request.json";
        private const string ResultPath  = "Library/SceneReplayAutomation/result.json";

        private static readonly JsonSerializerSettings Settings = new()
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            Formatting       = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore
        };

        /// <summary>Processes the pending request written by the SceneReplay Python CLI.</summary>
        [MenuItem("SceneReplay/Automation/Process Request")]
        public static void ProcessRequest()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ResultPath));
            try
            {
                AutomationRequest request = JsonConvert.DeserializeObject<AutomationRequest>(File.ReadAllText(RequestPath)) ??
                                            throw new InvalidOperationException("Automation request is empty.");
                WriteResult(Execute(request));
            }
            catch (Exception exception)
            {
                var diagnostic = DescribeFailure(exception);
                WriteResult(new AutomationResult
                {
                    Success = false,
                    Error = exception.Message,
                    Data = JToken.FromObject(diagnostic, JsonSerializer.Create(Settings))
                });
            }
        }

        /// <summary>Preserves structured failures for agents while retaining the legacy error message.</summary>
        public static ShapeDiagnostic DescribeFailure(Exception error)
        {
            if (error == null) throw new ArgumentNullException(nameof(error));
            if (error is ShapeValidationException validation)
                return new(validation.Code, ShapeDiagnosticSeverity.Error, validation.Message, validation.NodeId, validation.Path);
            if (error is ShapePatchException patch)
                return new(patch.Code, ShapeDiagnosticSeverity.Error, patch.Message, patch.NodeId, patch.Path);
            string code = "shape.automation.failed";
            string path = "/";
            if (error is JsonReaderException reader)
            {
                code = "shape.json.invalid";
                path = reader.Path;
            }
            else if (error.Message.StartsWith("shape.", StringComparison.Ordinal))
            {
                int separator = error.Message.IndexOf(':');
                if (separator > 0) code = error.Message.Substring(0, separator);
            }
            return new(code, ShapeDiagnosticSeverity.Error, error.Message, path: path);
        }

        private static AutomationResult Execute(AutomationRequest request)
        {
            ShapeJsonSerializer serializer = new();
            switch (request.Command)
            {
                case "scene-bind":
                    return Result(true, JToken.Parse(UnityNativeBinding.Bind(Selection.activeGameObject, request.Argument)));
                case "scene-unbind":
                    UnityNativeBinding.Unbind(Selection.activeGameObject);
                    return Result(true, new JObject { ["unbound"] = true });
                case "scene-recognize":
                    return Result(true, JToken.Parse(UnityPartRecognition.Report(Selection.activeGameObject, request.Offset, request.Limit)));
                case "scene-contacts":
                    return Result(true, JToken.Parse(UnityMeshContacts.Scan(Selection.activeGameObject,
                        request.Tolerance, request.Argument)));
                case "template":
                {
                    foreach (var provider in ShapeAutomationCatalogRegistry.GetProviders())
                    {
                        if (provider is not IParametricModelFactory factory) continue;
                        var shape = factory.Create(request.Argument, request.Width, request.Height,
                            request.ModelDepth, request.Rows, request.Bays);
                        if (shape != null) return Result(true, JToken.Parse(serializer.Serialize(shape)));
                    }
                    throw new ArgumentException("shape.template.unknown: no provider for the requested template.");
                }
                case "scene-review":
                    return Result(true, JToken.Parse(UnityVisualReview.Run(Selection.activeGameObject, request.Argument,
                        request.Passes, request.Resolution, request.GroundY, request.MaxCorrection)));
                case "library-add":
                    return Result(true, UnityAssetLibrary.Add(request.Argument, Read(request.Source), null));
                case "library-link":
                    return Result(true, UnityAssetLibrary.Add(request.Argument, null, request.Asset));
                case "library-list":
                    return Result(true, UnityAssetLibrary.List(request.Argument, request.Offset, request.Limit));
                case "library-get":
                    return Result(true, UnityAssetLibrary.Get(request.Argument));
                case "library-place":
                    return Result(true, UnityAssetLibrary.Place(request.Argument));
                case "scene-import-fbx":
                    return Result(true, JToken.Parse(UnityNativeBinding.ImportFbx(request.Source)));
                case "scene-annotate":
                    return Result(true, UnityPartRecognition.Annotate(Selection.activeGameObject, Read(request.Source)));
                case "scene-regions":
                    return Result(true, UnityMeshRegions.Inspect(Selection.activeGameObject, request.Argument));
                case "scene-split":
                    return Result(true, UnityMeshRegions.Split(Selection.activeGameObject, request.Argument));
                case "scene-vertices":
                    return Result(true, UnityRegionEdit.Preview(Selection.activeGameObject, Read(request.Source)));
                case "scene-fit-report":
                    return Result(true, UnityPrimitiveFit.Run(Selection.activeGameObject, request.Argument, true));
                case "scene-reconstruct":
                    return Result(true, UnityPrimitiveFit.Run(Selection.activeGameObject, request.Argument));
                case "scene-symmetry":
                    return Result(true, UnityRegionSymmetry.Inspect(Selection.activeGameObject, request.Argument));
                case "scene-plan":
                    return Result(true, UnityModelPlanner.Plan(Selection.activeGameObject, request.Argument, request.Focus));
                case "scene-refine":
                    return Result(true, UnitySilhouetteFit.Preview(Selection.activeGameObject, Read(request.Source)));
                case "scene-score":
                    return Result(true, UnityQualityBaseline.Capture(Selection.activeGameObject));
                case "scene-regress":
                {
                    var comparison = UnityQualityBaseline.Compare(Selection.activeGameObject, Read(request.Source));
                    return Result((bool)comparison["passed"], comparison);
                }
                case "scene-persist":
                    return Result(true, UnityGeneratedModelAssetStore.PersistSelection(Selection.activeGameObject));
                case "scene-surfaces":
                    return Result(true, UnityMeshRegions.Inspect(Selection.activeGameObject, request.Argument, true));
                case "scene-topology":
                    return Result(true, UnityMeshTopology.Inspect(Selection.activeGameObject, request.Argument));
                case "scene-boolean":
                    return Result(true, UnitySolidBoolean.Run(Selection.activeGameObject,Read(request.Source)));
                case "scene-surface-edit":
                    return Result(true, UnitySurfaceTools.Run(Selection.activeGameObject,Read(request.Source)));
                case "scene-hybrid":
                    return Result(true, UnityHybridRecovery.Create(Selection.activeGameObject));
                case "scene-task":
                {
                    var task = UnityModelTask.Run(Selection.activeGameObject, Read(request.Source));
                    return Result((bool)task["accepted"], task);
                }
                case "scene-cage":
                    return Result(true, UnityCageEdit.Preview(Selection.activeGameObject,Read(request.Source)));
                case "scene-graph":
                    return Result(true, UnityParameterGraph.Preview(Selection.activeGameObject,Read(request.Source)));
                case "scene-graph-read":
                    return Result(true, UnityParameterGraph.Read(Selection.activeGameObject));
                case "scene-optimize":
                {
                    var optimization = UnityGoalOptimizer.Run(Selection.activeGameObject,Read(request.Source));
                    return Result((bool)optimization["accepted"],optimization);
                }
                case "scene-segments":
                    return Result(true, UnityMeshRegions.Inspect(Selection.activeGameObject, request.Argument, segments:true));
                case "scene-infer":
                    return Result(true, UnityParameterGraph.Infer(Selection.activeGameObject));
                case "scene-seam":
                    return Result(true, UnityAssembly.Seam(Selection.activeGameObject,Read(request.Source)));
                case "scene-compare":
                    return Result(true, UnityGeometryEdit.Compare(Selection.activeGameObject,Read(request.Source)));
                case "scene-curvature":
                    return Result(true, UnityMeshRegions.Inspect(Selection.activeGameObject, request.Argument, curvature:true));
                case "scene-stitch":
                    return Result(true, UnitySeamRepair.Preview(Selection.activeGameObject,Read(request.Source)));
                case "scene-intent":
                    return Result(true, UnitySemanticModeling.Plan(Selection.activeGameObject,request.Argument));
                case "scene-model":
                    return Result(true, UnitySemanticModeling.Run(Selection.activeGameObject,request.Argument));
                case "scene-deform":
                    return Result(true, UnitySurfaceField.Preview(Selection.activeGameObject,Read(request.Source)));
                case "scene-field":
                    return Result(true, UnitySurfaceField.Inspect(Selection.activeGameObject,Read(request.Source)));
                case "scene-patch-fit":
                    return Result(true, UnityPatchFit.Preview(Selection.activeGameObject,Read(request.Source)));
                case "scene-joint":
                    return Result(true, UnityJointMotion.Preview(Selection.activeGameObject,Read(request.Source)));
                case "scene-search":
                    return Result(true, UnityPlanSearch.Run(Selection.activeGameObject,Read(request.Source)));
                case "scene-agent":
                    return Result(true, UnityModelAgent.Run(Selection.activeGameObject,Read(request.Source)));
                case "scene-features":
                    return Result(true, UnityMechanicalFeature.Inspect(Selection.activeGameObject,Read(request.Source)));
                case "scene-feature":
                    return Result(true, UnityMechanicalFeature.Preview(Selection.activeGameObject,Read(request.Source)));
                case "scene-repeat-parts":
                    return Result(true, UnityRepeatParts.Inspect(Selection.activeGameObject));
                case "scene-mechanical-assembly":
                    return Result(true, UnityMechanicalAssembly.Inspect(Selection.activeGameObject));
                case "scene-create":
                {
                    var root = UnitySceneAssets.Create(Read(request.Source));
                    var model = root.GetComponent<UnityShapeModel>();
                    model.TryGetNodeId(root.transform, out string id);
                    return Result(true, new JObject { ["root"] = id, ["name"] = root.name, ["bindings"] = model.BindingCount });
                }
                case "scene-export":
                    return Result(true, JToken.FromObject(UnitySceneAssets.Export(Selection.activeGameObject,
                        request.Argument), JsonSerializer.Create(Settings)));
                case "scene-assembly":
                    return Result(true, JToken.Parse(UnityAssembly.Infer(Selection.activeGameObject, request.Tolerance)));
                case "scene-fit":
                    return Result(true, JToken.Parse(UnityAssembly.Fit(Selection.activeGameObject,
                        Read(request.Source), request.Argument, request.MaxCorrection)));
                case "scene-save":
                    return Result(true, JToken.Parse(UnityModelHistory.Save(Selection.activeGameObject, request.Argument)));
                case "scene-history":
                    return Result(true, JToken.Parse(UnityModelHistory.List(Selection.activeGameObject, request.Offset, request.Limit)));
                case "scene-restore":
                    return Result(true, JToken.Parse(UnityModelHistory.Restore(Selection.activeGameObject, request.Argument)));
                case "scene-context":
                    return Result(true, JToken.Parse(UnityAgentContext.Read(Selection.activeGameObject,
                        request.Focus, request.Argument, request.Offset, request.Budget, request.Depth)));
                case "scene-geometry":
                    return Result(true, JToken.Parse(UnityGeometryEdit.Run(Selection.activeGameObject, Read(request.Source))));
                case "scene-quality":
                    return Result(true, JToken.Parse(UnitySceneQuality.Analyze(Selection.activeGameObject,
                        request.GroundY, request.Tolerance, request.MaxAspect, request.Repair, request.MaxCorrection)));
                case "scene-select":
                    return Result(true, JToken.Parse(UnityPartSelection.Select(Selection.activeGameObject, Read(request.Source))));
                case "scene-relate":
                    return Result(true, JToken.Parse(UnitySpatialRelations.Compare(Selection.activeGameObject,
                        request.Argument, request.Reference, request.Tolerance)));
                case "scene-preview":
                    return Result(true, JToken.Parse(UnityEditPreview.Preview(Selection.activeGameObject, Read(request.Source))));
                case "scene-apply":
                    return Result(true, new JObject
                    {
                        ["changed"] = UnityEditPreview.Apply(Selection.activeGameObject, request.Argument)
                    });
                case "scene-query":
                    return Result(true, JToken.Parse(UnityModelInventory.Query(Selection.activeGameObject,
                        request.Argument, request.Offset, request.Limit)));
                case "validate":
                {
                    ShapeDefinition definition = JsonConvert.DeserializeObject<ShapeDefinition>(Read(request.Source), Settings);
                    ShapeDiagnosticReport report = new ShapeDefinitionValidator().Analyze(definition);
                    return Result(report.IsValid, JToken.FromObject(report, JsonSerializer.Create(Settings)));
                }
                case "diff":
                {
                    ShapeDefinition before = serializer.DeserializeShape(Read(request.Source));
                    ShapeDefinition after  = serializer.DeserializeShape(Read(request.Other));
                    ShapeDiffReport report = new ShapeDefinitionDiffer().Compare(before, after);
                    return Result(true, JToken.FromObject(report, JsonSerializer.Create(Settings)));
                }
                case "patch":
                {
                    ShapeDefinition definition = serializer.DeserializeShape(Read(request.Source));
                    ShapePatchDocument patch    = serializer.DeserializePatch(Read(request.Other));
                    ShapePatchResult result     = new ShapePatchApplier().TryApply(definition, patch);
                    JToken data = result.Succeeded
                        ? JToken.Parse(serializer.Serialize(result.Definition))
                        : JToken.FromObject(result.Diagnostics, JsonSerializer.Create(Settings));
                    return Result(result.Succeeded, data);
                }
                case "quality":
                {
                    ShapeDefinition definition = serializer.DeserializeShape(Read(request.Source));
                    ShapeQualityPolicy policy   = serializer.DeserializeQualityPolicy(Read(request.Other));
                    ShapeQualityReport report   = new ShapeQualityGate().Evaluate(definition, policy);
                    return Result(report.Passed, JToken.FromObject(report, JsonSerializer.Create(Settings)));
                }
                case "inventory":
                {
                    ShapeDefinition definition = serializer.DeserializeShape(Read(request.Source));
                    ShapeDetailInventory inventory = serializer.DeserializeDetailInventory(Read(request.Other));
                    ShapeDetailCoverageReport report = new ShapeDetailCoverageAnalyzer().Analyze(definition, inventory);
                    return Result(report.Passed, JToken.FromObject(report, JsonSerializer.Create(Settings)));
                }
                case "plan":
                {
                    ShapeConstructionPlan plan = serializer.DeserializeConstructionPlan(Read(request.Source));
                    ShapeConstructionPlanReport report = new ShapeConstructionPlanEvaluator().Evaluate(plan);
                    return Result(report.Diagnostics.IsValid, JToken.FromObject(report, JsonSerializer.Create(Settings)));
                }
                case "step":
                {
                    ShapeDefinition definition = serializer.DeserializeShape(Read(request.Source));
                    ShapeConstructionPlan plan = serializer.DeserializeConstructionPlan(Read(request.Other));
                    ShapeConstructionStepResult result = new ShapeConstructionPlanExecutor().Apply(
                        definition, plan, request.Argument);
                    JObject data = new()
                    {
                        ["diagnostics"] = JToken.FromObject(result.Diagnostics, JsonSerializer.Create(Settings))
                    };
                    if (result.Succeeded)
                    {
                        data["definition"] = JToken.Parse(serializer.Serialize(result.Definition));
                        data["plan"] = JToken.FromObject(result.Plan, JsonSerializer.Create(Settings));
                    }
                    return Result(result.Succeeded, data);
                }
                case "game":
                {
                    ShapeDefinition definition = serializer.DeserializeShape(Read(request.Source));
                    ShapeGameMetadata metadata  = serializer.DeserializeGameMetadata(Read(request.Other));
                    ShapeGameMetadataReport report = new ShapeGameMetadataAnalyzer().Analyze(definition, metadata);
                    return Result(report.IsValid, JToken.FromObject(report, JsonSerializer.Create(Settings)));
                }
                case "discover":
                {
                    JsonSerializer json = JsonSerializer.Create(Settings);
                    JArray capabilities = new();
                    JArray templates    = new();
                    foreach (IShapeAutomationCatalogProvider provider in ShapeAutomationCatalogRegistry.GetProviders())
                    {
                        capabilities.Add(JToken.FromObject(provider.CreateCapabilities(), json));
                        templates.Add(JToken.FromObject(provider.CreateTemplates(), json));
                    }
                    JObject data = new()
                    {
                        ["capabilities"] = capabilities,
                        ["templates"]    = templates
                    };
                    return Result(true, data);
                }
                case "export-glb":
                {
                    ShapeDefinition definition = serializer.DeserializeShape(Read(request.Source));
                    if (string.IsNullOrWhiteSpace(request.Argument))
                        throw new InvalidOperationException("GLB export requires an output path.");
                    UnityEngine.GameObject generated = null;
                    try
                    {
                        foreach (IShapeAutomationModelCompiler compiler in ShapeAutomationCatalogRegistry.GetModelCompilers())
                        {
                            if (!compiler.CanCompile(definition))
                                continue;
                            generated = compiler.Compile(definition);
                            break;
                        }
                        if (generated == null)
                            throw new InvalidOperationException("No registered automation compiler supports this definition.");
                        UnityShapeGlbExportResult result = UnityShapeGlbExporter.Export(generated, request.Argument);
                        return Result(true, JToken.FromObject(result, JsonSerializer.Create(Settings)));
                    }
                    finally
                    {
                        if (generated != null)
                            UnityEngine.Object.DestroyImmediate(generated);
                    }
                }
                default:
                    throw new InvalidOperationException($"Unknown automation command '{request.Command}'.");
            }
        }

        private static string Read(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("Automation command requires an input path.");
            return File.ReadAllText(Path.GetFullPath(path));
        }

        private static AutomationResult Result(bool success, JToken data) =>
            new() { Success = success, Data = data };

        private static void WriteResult(AutomationResult result)
        {
            File.WriteAllText(ResultPath, JsonConvert.SerializeObject(result, Settings));
        }

        [Serializable]
        private sealed class AutomationRequest
        {
            public string Command { get; set; }
            public string Source { get; set; }
            public string Other { get; set; }
            public string Argument { get; set; }
            public int Passes { get; set; }
            public int Resolution { get; set; } = 384;
            public float Width { get; set; }
            public float Height { get; set; }
            public float ModelDepth { get; set; }
            public int Rows { get; set; }
            public int Bays { get; set; }
            public string Focus { get; set; }
            public int Budget { get; set; } = 4096;
            public int Depth { get; set; } = 64;
            public float GroundY { get; set; }
            public float MaxAspect { get; set; } = 20;
            public float MaxCorrection { get; set; } = 0.25f;
            public bool Repair { get; set; }
            public string Asset { get; set; }
            public string Reference { get; set; }
            public float Tolerance { get; set; } = 0.001f;
            public int Offset { get; set; }
            public int Limit { get; set; } = 32;
        }

        [Serializable]
        private sealed class AutomationResult
        {
            public bool Success { get; set; }
            public string Error { get; set; }
            public JToken Data { get; set; }
        }
    }
}
