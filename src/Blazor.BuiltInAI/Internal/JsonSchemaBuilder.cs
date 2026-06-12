using System.Reflection;
using System.Text.Json;
using Blazor.BuiltInAI.Abstractions.Tools;

namespace Blazor.BuiltInAI.Internal;

/// <summary>
/// Builds Chrome-compatible JSON Schema strings for use with <c>responseConstraint</c>.
/// </summary>
internal static class JsonSchemaBuilder
{
    /// <summary>
    /// Builds a JSON Schema that constrains the model to select one tool by name
    /// and emit an unconstrained parameters object.
    /// </summary>
    /// <remarks>
    /// Parameters are left as <c>{ "type": "object" }</c> (unconstrained) so the model has
    /// freedom to produce valid JSON without fighting strict grammar constraints on nested shapes.
    /// If unconstrained output causes deserialization failures in practice, upgrade by replacing
    /// the parameters value with <c>BuildSchemaObject(tool.ParameterType)</c> per tool.
    /// </remarks>
    internal static string BuildToolDispatchSchema(IReadOnlyList<IAiToolDescriptor> tools)
    {
        var schema = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object>
            {
                ["tool"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["enum"] = tools.Select(t => (object)t.Name).ToArray()
                },
                ["parameters"] = new Dictionary<string, object>
                {
                    ["type"] = "object"
                }
            },
            ["required"] = new string[] { "tool", "parameters" }
        };

        return JsonSerializer.Serialize(schema);
    }

    /// <summary>
    /// Builds a JSON Schema for the given type. Used to constrain the final answer
    /// when <c>TResult</c> is a structured type rather than a plain string.
    /// </summary>
    internal static string BuildTypeSchema(Type type) =>
        JsonSerializer.Serialize(BuildSchemaObject(type));

    internal static Dictionary<string, object> BuildSchemaObject(Type type)
    {
        var underlyingNullable = Nullable.GetUnderlyingType(type);
        if (underlyingNullable is not null)
        {
            return BuildSchemaObject(underlyingNullable);
        }

        if (type.IsInterface)
        {
            throw new NotSupportedException(
                $"Interface type '{type.FullName}' cannot be used for JSON schema generation. Provide a concrete POCO type.");
        }

        if (type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
        {
            throw new NotSupportedException(
                $"Collection type '{type.FullName}' is not supported for JSON schema generation. Use a POCO type with explicit properties.");
        }

        if (type == typeof(string))
        {
            return new() { ["type"] = "string" };
        }

        if (type == typeof(bool))
        {
            return new() { ["type"] = "boolean" };
        }

        if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
        {
            return new() { ["type"] = "integer" };
        }

        if (type == typeof(double) || type == typeof(float) || type == typeof(decimal))
        {
            return new() { ["type"] = "number" };
        }

        var propsSchema = new Dictionary<string, object>();
        var required = new List<string>();

        var nullabilityContext = new NullabilityInfoContext();

        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                  .Where(static p => p.CanRead))
        {
            var propName = JsonNamingPolicy.CamelCase.ConvertName(prop.Name);
            propsSchema[propName] = BuildSchemaObject(prop.PropertyType);

            // Only mark as required if the property is non-nullable.
            var isValueTypeNullable = Nullable.GetUnderlyingType(prop.PropertyType) is not null;
            var isRefTypeNullable = prop.PropertyType.IsClass
                && nullabilityContext.Create(prop).WriteState == NullabilityState.Nullable;

            if (!isValueTypeNullable && !isRefTypeNullable)
            {
                required.Add(propName);
            }
        }

        return new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = propsSchema,
            ["required"] = required.ToArray()
        };
    }
}
