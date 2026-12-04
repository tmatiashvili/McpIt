using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

public static class ParameterClassifier
{
    // Fully-qualified format WITHOUT special-type keywords (so int -> global::System.Int32),
    // but keeping nullable reference type annotations (so string? stays string?).
    private static readonly SymbolDisplayFormat TypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            (SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
                & ~SymbolDisplayMiscellaneousOptions.UseSpecialTypes)
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    // Formats a type exactly as Classify does for a parameter (used for [McpToolBody] types).
    internal static string FormatType(ITypeSymbol type) => type.ToDisplayString(TypeFormat);

    public static ParameterModel Classify(IParameterSymbol p, string route)
    {
        var typeName = p.Type.ToDisplayString(TypeFormat);
        var source = DetermineSource(p, route);
        var constraints = ExtractConstraints(p);
        var (emittedType, defaultValue) = Optionality(p, typeName, source, route);
        return new ParameterModel(p.Name, emittedType, source, Description: GetDescriptionAttribute(p),
            Constraints: constraints, DefaultValue: defaultValue);
    }

    // ---------------------------------------------------------------------------
    // Optional parameters (issue #16). A parameter is optional when MVC would not require it:
    // it has a default value, is a nullable value type, is an annotated nullable reference type,
    // or is a reference type in a nullable-oblivious context (not for [FromBody], which MVC still
    // requires there). Route parameters are optional only for {x?} / {x=default} tokens.
    // [Required] and [BindRequired] always keep a parameter required. An optional parameter gets
    // a default value in the generated signature, so the MCP SDK leaves it out of "required" and
    // accepts a call without it; a reference/value type defaulting to null becomes nullable.
    // ---------------------------------------------------------------------------

    private const string RequiredAttributeFqn = "System.ComponentModel.DataAnnotations.RequiredAttribute";
    private const string BindRequiredAttributeFqn = "Microsoft.AspNetCore.Mvc.ModelBinding.BindRequiredAttribute";

    private static (string TypeName, string? DefaultValue) Optionality(
        IParameterSymbol p, string typeName, ParameterSource source, string route)
    {
        if (HasAttribute(p, RequiredAttributeFqn) || HasAttribute(p, BindRequiredAttributeFqn))
            return (typeName, null);

        if (source == ParameterSource.Route)
        {
            var token = RouteTokens.FindParameter(route, p.Name);
            if (token is not { CanBeOmitted: true }) return (typeName, null);
            if (p.HasExplicitDefaultValue) return (typeName, FormatDefault(p));
            return (MakeNullable(typeName), "null");
        }

        if (p.HasExplicitDefaultValue)
        {
            var value = FormatDefault(p);
            // `string s = null` in an oblivious context: emit `string? s = null` (no CS8625).
            return (value == "null" ? MakeNullable(typeName) : typeName, value);
        }

        if (IsNullableValueType(p.Type)) return (typeName, "null");

        if (p.Type.IsReferenceType)
        {
            if (p.NullableAnnotation == NullableAnnotation.Annotated) return (MakeNullable(typeName), "null");
            if (p.NullableAnnotation == NullableAnnotation.None && source != ParameterSource.Body)
                return (MakeNullable(typeName), "null");
        }

        return (typeName, null);
    }

    private static bool HasAttribute(IParameterSymbol p, string fqn) =>
        p.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == fqn);

    private static bool IsNullableValueType(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true } g &&
        g.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T;

    private static string MakeNullable(string typeName) =>
        typeName.EndsWith("?", System.StringComparison.Ordinal) ? typeName : typeName + "?";

    // The parameter's compile-time default as a C# expression valid for the generated parameter.
    private static string FormatDefault(IParameterSymbol p)
    {
        var value = p.ExplicitDefaultValue;
        var type = p.Type;
        if (value is null)
            return type.IsReferenceType || IsNullableValueType(type) ? "null" : "default";

        var underlying = IsNullableValueType(type) ? ((INamedTypeSymbol)type).TypeArguments[0] : type;
        if (underlying.TypeKind == TypeKind.Enum)
            return "(" + FormatType(underlying) + ")(" +
                System.Convert.ToString(value, CultureInfo.InvariantCulture) + ")";

        return value switch
        {
            string s => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(s, quote: true),
            char c => Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(c, quote: true),
            bool b => b ? "true" : "false",
            float f => float.IsNaN(f) ? "float.NaN"
                : float.IsPositiveInfinity(f) ? "float.PositiveInfinity"
                : float.IsNegativeInfinity(f) ? "float.NegativeInfinity"
                : f.ToString("R", CultureInfo.InvariantCulture) + "F",
            double d => double.IsNaN(d) ? "double.NaN"
                : double.IsPositiveInfinity(d) ? "double.PositiveInfinity"
                : double.IsNegativeInfinity(d) ? "double.NegativeInfinity"
                : d.ToString("R", CultureInfo.InvariantCulture) + "D",
            decimal m => m.ToString(CultureInfo.InvariantCulture) + "M",
            long l => l.ToString(CultureInfo.InvariantCulture) + "L",
            ulong ul => ul.ToString(CultureInfo.InvariantCulture) + "UL",
            uint ui => ui.ToString(CultureInfo.InvariantCulture) + "U",
            _ => System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? "default",
        };
    }

    // [Description("...")] on the action/handler parameter. An XML <param> description, applied
    // by ModelBuilder after classification, takes precedence over it.
    private static string? GetDescriptionAttribute(IParameterSymbol p)
    {
        foreach (var a in p.GetAttributes())
        {
            if (a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DescriptionAttribute" &&
                a.ConstructorArguments.Length > 0 &&
                a.ConstructorArguments[0].Value is string s &&
                !string.IsNullOrWhiteSpace(s))
                return s;
        }
        return null;
    }

    private static ParameterSource DetermineSource(IParameterSymbol p, string route)
    {
        // Matches every token form ({id:int}, {id?}, {id=5}, {**id}) case-insensitively, on the
        // combined controller + action template (issue #13).
        if (RouteTokens.FindParameter(route, p.Name) is not null)
            return ParameterSource.Route;

        var hasFromBody = p.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "Microsoft.AspNetCore.Mvc.FromBodyAttribute");
        if (hasFromBody) return ParameterSource.Body;

        if (IsComplex(p.Type)) return ParameterSource.Body;

        return ParameterSource.Query;
    }

    // ---------------------------------------------------------------------------
    // DataAnnotation constraint extraction.
    // Supported set: [Required], [Range], [StringLength], [MinLength], [MaxLength],
    // [RegularExpression]. All other attributes are silently ignored.
    //
    // The produced spec string has the form:
    //   req|range:MIN:MAX|strlen:MIN:MAX|minlen:N|maxlen:N|regex:PATTERN
    // where each segment is optional and they appear in the stable order above.
    // [regex:PATTERN] is always LAST because patterns can themselves contain '|'.
    // ---------------------------------------------------------------------------

    private static string? ExtractConstraints(IParameterSymbol p)
    {
        var reqEntries = new List<string>();
        var rangeEntries = new List<string>();
        var strlenEntries = new List<string>();
        var minlenEntries = new List<string>();
        var maxlenEntries = new List<string>();
        string? regexEntry = null;

        foreach (var attr in p.GetAttributes())
        {
            var fqn = attr.AttributeClass?.ToDisplayString();
            switch (fqn)
            {
                case "System.ComponentModel.DataAnnotations.RequiredAttribute":
                    reqEntries.Add("req");
                    break;

                case "System.ComponentModel.DataAnnotations.RangeAttribute":
                    // Only the (int,int) and (double,double) constructors are reconstructable;
                    // the (Type,string,string) form is skipped.
                    if (attr.ConstructorArguments.Length >= 2)
                    {
                        var minFmt = FormatNumericConstant(attr.ConstructorArguments[0]);
                        var maxFmt = FormatNumericConstant(attr.ConstructorArguments[1]);
                        if (minFmt is not null && maxFmt is not null)
                            rangeEntries.Add($"range:{minFmt}:{maxFmt}");
                    }
                    break;

                case "System.ComponentModel.DataAnnotations.StringLengthAttribute":
                    if (attr.ConstructorArguments.Length >= 1
                        && attr.ConstructorArguments[0].Value is int maxLen)
                    {
                        // MinimumLength is a named (property-set) argument.
                        var minLenRaw = attr.NamedArguments
                            .FirstOrDefault(kv => kv.Key == "MinimumLength").Value.Value;
                        var minLen = minLenRaw as int?;
                        var entry = (minLen.HasValue && minLen.Value > 0)
                            ? $"strlen:{minLen.Value}:{maxLen}"
                            : $"strlen::{maxLen}";
                        strlenEntries.Add(entry);
                    }
                    break;

                case "System.ComponentModel.DataAnnotations.MinLengthAttribute":
                    if (attr.ConstructorArguments.Length >= 1
                        && attr.ConstructorArguments[0].Value is int minLenVal)
                        minlenEntries.Add($"minlen:{minLenVal}");
                    break;

                case "System.ComponentModel.DataAnnotations.MaxLengthAttribute":
                    if (attr.ConstructorArguments.Length >= 1
                        && attr.ConstructorArguments[0].Value is int maxLenVal)
                        maxlenEntries.Add($"maxlen:{maxLenVal}");
                    break;

                case "System.ComponentModel.DataAnnotations.RegularExpressionAttribute":
                    // Stored last: regex pattern can contain '|'.
                    if (attr.ConstructorArguments.Length >= 1
                        && attr.ConstructorArguments[0].Value is string pattern
                        && !string.IsNullOrEmpty(pattern))
                        regexEntry = $"regex:{pattern}";
                    break;
            }
        }

        var parts = new List<string>();
        parts.AddRange(reqEntries);
        parts.AddRange(rangeEntries);
        parts.AddRange(strlenEntries);
        parts.AddRange(minlenEntries);
        parts.AddRange(maxlenEntries);
        if (regexEntry is not null) parts.Add(regexEntry);

        return parts.Count > 0 ? string.Join("|", parts) : null;
    }

    // Formats the numeric value inside a TypedConstant for storage in the spec string.
    // Integers are stored without a decimal point; doubles always include one so the
    // emitter can distinguish the constructor overload to use.
    private static string? FormatNumericConstant(TypedConstant tc)
    {
        return tc.Value switch
        {
            int i    => i.ToString(CultureInfo.InvariantCulture),
            long l   => l.ToString(CultureInfo.InvariantCulture),
            double d => FormatDouble(d),
            float f  => FormatDouble((double)f),
            _        => null
        };
    }

    private static string FormatDouble(double d)
    {
        var s = d.ToString("R", CultureInfo.InvariantCulture);
        // Ensure the stored value always contains a '.' so the emitter knows to use
        // the double constructor overload rather than the int one.
        return s.IndexOf('.') >= 0 ? s : s + ".0";
    }

    private static bool IsComplex(ITypeSymbol type)
    {
        if (type.SpecialType != SpecialType.None) return false; // string, int, bool, etc.
        if (type.TypeKind == TypeKind.Enum) return false;
        if (type is INamedTypeSymbol { IsGenericType: true } g &&
            g.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T)
            return false; // Nullable<primitive>
        if (IsSimpleFramework(type)) return false;
        return type.TypeKind is TypeKind.Class or TypeKind.Struct;
    }

    // Types MVC binds from a single string (they have a string TypeConverter) although they are
    // not C# special types: a Guid or DateTimeOffset argument is a route or query value, never a
    // JSON body (issue #13).
    private static readonly HashSet<string> SimpleFrameworkTypes = new()
    {
        "System.Guid", "System.DateTimeOffset", "System.TimeSpan", "System.DateOnly", "System.TimeOnly",
        "System.Uri", "System.Version", "System.Half", "System.Int128", "System.UInt128",
        "System.Numerics.BigInteger",
    };

    private static bool IsSimpleFramework(ITypeSymbol type) =>
        SimpleFrameworkTypes.Contains(type.ToDisplayString());
}
