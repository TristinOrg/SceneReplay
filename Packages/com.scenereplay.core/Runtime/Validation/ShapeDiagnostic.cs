using System;

namespace SceneReplay
{
    /// <summary>
    /// Describes one machine-readable problem found in a SceneReplay document.
    /// </summary>
    public sealed class ShapeDiagnostic
    {
        /// <summary>Initializes an immutable diagnostic.</summary>
        public ShapeDiagnostic(
            string                  code,
            ShapeDiagnosticSeverity severity,
            string                  message,
            string                  nodeId = null,
            string                  path = null)
        {
            if (string.IsNullOrWhiteSpace(code))
                throw new ArgumentException("A diagnostic requires a stable code.", nameof(code));
            if (string.IsNullOrWhiteSpace(message))
                throw new ArgumentException("A diagnostic requires a message.", nameof(message));

            Code     = code;
            Severity = severity;
            Message  = message;
            NodeId   = nodeId;
            Path     = path;
        }

        /// <summary>Gets the stable machine-readable diagnostic code.</summary>
        public string Code { get; }

        /// <summary>Gets the diagnostic severity.</summary>
        public ShapeDiagnosticSeverity Severity { get; }

        /// <summary>Gets the human-readable diagnostic message.</summary>
        public string Message { get; }

        /// <summary>Gets a deterministic recovery hint for an agent or authoring tool.</summary>
        public string Suggestion => Code switch
        {
            "shape.instance.duplicate" => "Rename the colliding node or change the nested mirror axis.",
            "shape.node.id.duplicate" => "Use unique node IDs and remove repeated or cyclic child references.",
            "shape.limit.instances" => "Reduce nested mirrors or split the model.",
            "shape.limit.depth" => "Flatten the hierarchy or move the subtree closer to the root.",
            "shape.limit.vertices" => "Reduce mesh subdivisions or instance count before generating again.",
            "shape.limit.time" => "Split the generation into smaller batches or simplify the model.",
            "shape.edit.conflict" or "shape.preview.stale" or "shape.target.missing" =>
                "Run scene-query on the intended selection and create a new scene-preview before applying.",
            "shape.json.invalid" => "Fix the JSON at the reported path and retry.",
            "shape.patch.unsupported" => "For live edits supply only name or the complete position, eulerAngles and scale.",
            "shape.limit.nodes" => "Split the model into smaller definitions.",
            "shape.parameter.finite" => "Replace the parameter with a finite number.",
            "shape.transform.finite" => "Use finite position, Euler angles and scale components.",
            _ when Code.StartsWith("shape.patch.", StringComparison.Ordinal) =>
                "Refresh the node inventory and retry the indicated operation on the current revision.",
            _ => "Correct the reported value and validate the document again."
        };

        /// <summary>Gets the affected semantic node ID, when available.</summary>
        public string NodeId { get; }

        /// <summary>Gets the affected JSON-style document path, when available.</summary>
        public string Path { get; }
    }
}
