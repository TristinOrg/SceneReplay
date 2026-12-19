namespace SceneReplay.Unity.Editor
{
    /// <summary>Provides portable definitions to the agent without creating scene objects.</summary>
    public interface IParametricModelFactory
    {
        /// <summary>Returns null for templates owned by a different provider.</summary>
        ShapeDefinition Create(string kind, float width, float height, float depth, int rows, int bays);
    }
}
