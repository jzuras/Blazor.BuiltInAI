using System.Globalization;
using System.Text;
using Blazor.BuiltInAI.Models;

namespace Blazor.BuiltInAI.Internal;

/// <summary>
/// Builds the routing system prompt injected into <c>initialPrompts</c> when tools are
/// declared on <c>AiSessionOptions.Tools</c>.
/// </summary>
/// <remarks>
/// This prompt is the kludge side of the tool-calling implementation. It instructs the
/// model to emit structured JSON when a tool is needed. When Chrome ships native tool
/// calling, this class will be removed and tools will be passed directly to
/// <c>LanguageModel.create()</c>. See <c>tool-calling-plan.md</c>.
/// </remarks>
internal static class ToolRoutingPromptBuilder
{
    internal static string Build(IReadOnlyList<AiLanguageModelTool> tools)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You have access to the following tools:");
        foreach (var tool in tools)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {FormatSignature(tool)} — {tool.Description}");
        }

        sb.AppendLine();
        sb.AppendLine("When one or more tools are needed, your ENTIRE response must be raw JSON tool calls only — one JSON object per line, no code fences, no markdown, nothing else before or after.");

        if (tools.Count > 0)
        {
            sb.AppendLine("Call format examples (one per tool):");
            foreach (var tool in tools)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {{\"tool\":\"{tool.Name}\"{BuildExampleArgs(tool)}}}");
            }
        }

        sb.AppendLine("If multiple tools are needed, one line per call — no other text.");
        sb.AppendLine("Never say you lack real-time data — use the tools.");
        sb.Append("For messages that need no tools, answer normally.");

        return sb.ToString();
    }

    private static string FormatSignature(AiLanguageModelTool tool)
    {
        var sb = new StringBuilder(tool.Name);
        sb.Append('(');

        if (tool.InputSchema.TryGetProperty("properties", out var props))
        {
            var first = true;
            foreach (var prop in props.EnumerateObject())
            {
                if (!first)
                {
                    sb.Append(", ");
                }

                first = false;
                var typeName = prop.Value.TryGetProperty("type", out var typeEl)
                    ? typeEl.GetString() ?? "any"
                    : "any";
                sb.Append(CultureInfo.InvariantCulture, $"{prop.Name}: {typeName}");
            }
        }

        sb.Append(')');
        return sb.ToString();
    }

    private static string BuildExampleArgs(AiLanguageModelTool tool)
    {
        if (!tool.InputSchema.TryGetProperty("properties", out var props))
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var prop in props.EnumerateObject())
        {
            var typeName = prop.Value.TryGetProperty("type", out var typeEl)
                ? typeEl.GetString()
                : "string";

            var exampleValue = typeName switch
            {
                "integer" => "0",
                "number"  => "0.0",
                "boolean" => "false",
                _         => $"\"<{prop.Name}>\"",
            };

            sb.Append(CultureInfo.InvariantCulture, $",\"{prop.Name}\":{exampleValue}");
        }

        return sb.ToString();
    }
}
