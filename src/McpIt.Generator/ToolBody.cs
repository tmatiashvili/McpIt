using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

/// <summary>
/// [McpToolBody(typeof(T))]: a declared JSON request body for actions/handlers that read
/// Request.Body themselves. Shared by the controller, minimal-API and manifest pipelines so the
/// tool's <c>body</c> argument and its manifest entry always agree.
/// </summary>
internal static class ToolBody
{
    internal const string AttributeFqn = "McpIt.McpToolBodyAttribute";

    // Preferred name of the synthesized argument; "requestBody" only if a real parameter of the
    // action is already called "body".
    private const string PreferredName = "body";
    private const string FallbackName = "requestBody";

    internal static AttributeData? Find(ISymbol method) =>
        method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == AttributeFqn);

    // The declared body type, or null when the typeof argument is missing or does not bind.
    internal static ITypeSymbol? ReadType(AttributeData attr) =>
        attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is ITypeSymbol t
            ? Usable(t)
            : null;

    internal static ITypeSymbol? Usable(ITypeSymbol? t) =>
        t is null || t.TypeKind == TypeKind.Error || t is ITypeParameterSymbol ? null : t;

    internal static string? ReadDescription(AttributeData attr) =>
        attr.NamedArguments.FirstOrDefault(kv => kv.Key == "Description").Value.Value is string s &&
        !string.IsNullOrWhiteSpace(s)
            ? s
            : null;

    internal static string ChooseName(IEnumerable<string> existingParameterNames) =>
        existingParameterNames.Contains(PreferredName, StringComparer.Ordinal) ? FallbackName : PreferredName;

    /// <summary>
    /// Appends the synthesized body parameter to <paramref name="parameters"/> unless the tool
    /// already has a request-body parameter. Returns the (possibly extended) parameters, the
    /// name of the added parameter (null if none was added) and the name of the conflicting
    /// existing body parameter (non-null only when the attribute had to be ignored: MCPGEN006).
    /// </summary>
    internal static (ParameterModel[] Parameters, string? AddedName, string? ConflictingParameter) Apply(
        ParameterModel[] parameters, ITypeSymbol? bodyType, string? description)
    {
        if (bodyType is null) return (parameters, null, null);

        var existingBody = parameters.FirstOrDefault(p => p.Source is ParameterSource.Body or ParameterSource.Form);
        if (existingBody is not null) return (parameters, null, existingBody.Name);

        var name = ChooseName(parameters.Select(p => p.Name));
        var model = new ParameterModel(
            name, ParameterClassifier.FormatType(bodyType), ParameterSource.Body, Description: description);
        return (parameters.Concat(new[] { model }).ToArray(), name, null);
    }
}
