using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using McpIt.Generator.Internal;
using Microsoft.CodeAnalysis;

namespace McpIt.Generator;

// ---------------------------------------------------------------------------
// File uploads and [FromForm] arguments (issue #23). The endpoint reads them from a
// multipart/form-data body, so the generated tool sends one (McpIt.McpFormBody) instead of JSON:
//   - IFormFile                                   -> McpFileArgument      (one file part)
//   - IFormFileCollection, IFormFile[], List<..>,
//     IEnumerable<IFormFile>, ...                 -> McpFileArgument[]    (repeated file parts)
//   - [FromForm] simple value / simple collection -> the same type        (text part(s))
//   - [FromForm] complex model                    -> a generated class mirroring the model, with
//     file members as McpFileArgument(/[]) and its other members as form fields, named as MVC
//     binds them ("Name", "Parent.Child", or "prefix.Name" with [FromForm(Name = "prefix")]).
// Types are recognized by full name, so the generator needs no ASP.NET Core reference.
// ---------------------------------------------------------------------------
public static partial class ParameterClassifier
{
    private const string FromFormAttributeFqn = "Microsoft.AspNetCore.Mvc.FromFormAttribute";
    private const string FormFileFqn = "Microsoft.AspNetCore.Http.IFormFile";
    private const string FormFileCollectionFqn = "Microsoft.AspNetCore.Http.IFormFileCollection";
    internal const string FileArgumentType = "global::McpIt.McpFileArgument";

    // Member attributes that bind a [FromForm] model member from somewhere other than the form:
    // such members are left out of the tool argument.
    private static readonly HashSet<string> NonFormMemberAttributes = new()
    {
        "Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute", FromBodyAttributeFqn, FromQueryAttributeFqn,
        FromRouteAttributeFqn, "Microsoft.AspNetCore.Mvc.FromServicesAttribute",
        "Microsoft.AspNetCore.Mvc.FromHeaderAttribute", "Microsoft.AspNetCore.Http.FromKeyedServicesAttribute",
        "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute",
    };

    private static readonly HashSet<string> FormNameAttributes = new()
    {
        FromFormAttributeFqn, "Microsoft.AspNetCore.Mvc.BindPropertyAttribute",
        "Microsoft.AspNetCore.Mvc.ModelBinderAttribute",
    };

    /// <summary>
    /// The file kind of <paramref name="type"/>: File for IFormFile, Files for IFormFileCollection
    /// and arrays / collections of IFormFile; null for anything else.
    /// </summary>
    internal static FormPartKind? FileKind(ITypeSymbol type)
    {
        var name = FullName(type);
        if (name == FormFileFqn) return FormPartKind.File;
        if (name == FormFileCollectionFqn) return FormPartKind.Files;
        if (type is IArrayTypeSymbol array)
            return FullName(array.ElementType) == FormFileFqn ? FormPartKind.Files : null;
        if (type is not INamedTypeSymbol named) return null;
        var enumerable = named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
            ? named
            : named.AllInterfaces.FirstOrDefault(i =>
                i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
        return enumerable is not null && FullName(enumerable.TypeArguments[0]) == FormFileFqn ? FormPartKind.Files : null;
    }

    /// <summary>The C# type of the tool argument that carries a file of <paramref name="kind"/>.</summary>
    internal static string FileArgumentTypeFor(FormPartKind kind) =>
        kind == FormPartKind.File ? FileArgumentType : FileArgumentType + "[]";

    private static string? FullName(ITypeSymbol type) =>
        type is INamedTypeSymbol { ContainingNamespace: { } ns } named && !named.IsGenericType
            ? ns.ToDisplayString() + "." + named.Name
            : null;

    private static ParameterModel? TryClassifyForm(
        IParameterSymbol p, string typeName, string route, string? description, string? constraints)
    {
        var fromForm = FindAttribute(p, FromFormAttributeFqn);
        var fileKind = FileKind(p.Type);
        if (fromForm is null && fileKind is null) return null;

        var explicitName = fromForm is null ? null : NamedString(fromForm, "Name");
        var hasExplicitName = !string.IsNullOrEmpty(explicitName);
        var key = hasExplicitName ? explicitName! : p.Name;

        if (fileKind is { } kind)
        {
            var (fileType, fileDefault) = Optionality(p, FileArgumentTypeFor(kind), ParameterSource.Form, route);
            return new ParameterModel(p.Name, fileType, ParameterSource.Form, description,
                RequiredOnly(constraints), fileDefault,
                FormParts: new EquatableArray<FormPart>(new[] { new FormPart(kind, key, string.Empty) }));
        }

        if (IsSimpleScalar(p.Type) || IsSimpleCollection(p.Type) || !IsComplex(p.Type))
        {
            var (fieldType, fieldDefault) = Optionality(p, typeName, ParameterSource.Form, route);
            return new ParameterModel(p.Name, fieldType, ParameterSource.Form, description, constraints, fieldDefault,
                FormParts: new EquatableArray<FormPart>(new[] { new FormPart(FormPartKind.Field, key, string.Empty) }));
        }

        // A [FromForm] model: MVC creates it even when no key is present, so the argument is
        // optional unless explicitly required (as for [FromQuery] objects, #15). Without an explicit
        // name MVC falls back to the empty prefix, so members are sent under their own names.
        var className = PascalCase(p.Name) + "Form";
        var required = IsExplicitlyRequired(p);
        var (modelType, modelDefault) = required ? (className, (string?)null) : (className + "?", "null");
        var rootOp = required ? "." : "?.";
        var keyPrefix = hasExplicitName ? explicitName + "." : string.Empty;

        var properties = new List<FormModelProperty>();
        var parts = new List<FormPart>();
        foreach (var (prop, attributes) in BindableProperties(p.Type, asParameters: false))
        {
            if (attributes.Any(a => NonFormMemberAttributes.Contains(AttributeName(a)))) continue;

            var memberKey = keyPrefix + FormMemberName(prop, attributes);
            var access = rootOp + Identifier(prop.Name);
            var memberRequired = attributes.Any(a => AttributeName(a) is RequiredAttributeFqn or BindRequiredAttributeFqn)
                || (prop.Type.IsReferenceType && prop.NullableAnnotation == NullableAnnotation.NotAnnotated);
            var memberDescription = PropertyDescription(prop);
            var memberConstraints = ExtractConstraints(prop);

            string memberType;
            if (FileKind(prop.Type) is { } memberKind)
            {
                memberType = FileArgumentTypeFor(memberKind) + (memberRequired ? string.Empty : "?");
                memberConstraints = RequiredOnly(memberConstraints);
                parts.Add(new FormPart(memberKind, memberKey, access));
            }
            else if (IsSimpleScalar(prop.Type) || IsSimpleCollection(prop.Type))
            {
                memberType = MemberType(prop.Type, memberRequired);
                parts.Add(new FormPart(FormPartKind.Field, memberKey, access));
            }
            else if (IsNestedFormModel(prop.Type))
            {
                // A nested object keeps its own type in the schema and is sent as "Parent.Child"
                // fields. Nested objects holding files, and collections of objects, are not supported.
                memberType = MemberType(prop.Type, memberRequired);
                FlattenForm(prop.Type, access + "?.", memberKey + ".", depth: 1,
                    new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default) { UnwrapNullable(p.Type) }, parts);
            }
            else
            {
                continue;
            }

            properties.Add(new FormModelProperty(Identifier(prop.Name), memberType, memberDescription,
                memberConstraints, memberRequired));
        }

        return new ParameterModel(p.Name, modelType, ParameterSource.Form, description,
            RequiredOnly(constraints), modelDefault,
            FormParts: new EquatableArray<FormPart>(parts.ToArray()),
            FormModelClass: className,
            FormModelProperties: new EquatableArray<FormModelProperty>(properties.ToArray()));
    }

    // Simple members of a nested [FromForm] object, as "Parent.Child" fields (MVC's naming).
    private static void FlattenForm(ITypeSymbol type, string accessPrefix, string keyPrefix, int depth,
        HashSet<ITypeSymbol> visiting, List<FormPart> parts)
    {
        type = UnwrapNullable(type);
        if (!visiting.Add(type)) return;

        foreach (var (prop, attributes) in BindableProperties(type, asParameters: false))
        {
            if (attributes.Any(a => NonFormMemberAttributes.Contains(AttributeName(a)))) continue;
            var key = keyPrefix + FormMemberName(prop, attributes);
            var access = accessPrefix + Identifier(prop.Name);

            if (IsSimpleScalar(prop.Type) || IsSimpleCollection(prop.Type))
                parts.Add(new FormPart(FormPartKind.Field, key, access));
            else if (depth + 1 < MaxFlattenDepth && IsNestedFormModel(prop.Type))
                FlattenForm(prop.Type, access + "?.", key + ".", depth + 1, visiting, parts);
        }

        visiting.Remove(type);
    }

    // A class (not a collection, not an interface) without file members: kept in the schema with its
    // own type and sent as nested fields.
    private static bool IsNestedFormModel(ITypeSymbol type)
    {
        type = UnwrapNullable(type);
        if (type.TypeKind != TypeKind.Class || !IsComplex(type)) return false;
        if (type.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_IEnumerable
            || i.SpecialType == SpecialType.System_Collections_IEnumerable)) return false;
        return !ContainsFile(type, depth: 0, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
    }

    private static bool ContainsFile(ITypeSymbol type, int depth, HashSet<ITypeSymbol> visiting)
    {
        if (depth >= MaxFlattenDepth || !visiting.Add(type)) return false;
        foreach (var (prop, _) in BindableProperties(type, asParameters: false))
        {
            if (FileKind(prop.Type) is not null) return true;
            if (prop.Type.TypeKind == TypeKind.Class && IsComplex(prop.Type) && ContainsFile(prop.Type, depth + 1, visiting))
                return true;
        }
        return false;
    }

    // The mirror property's type: required members keep the model's type; optional ones become
    // nullable, so an argument the agent leaves out is not sent and the model keeps its default.
    private static string MemberType(ITypeSymbol type, bool required)
    {
        var name = FormatType(type);
        if (required) return name;
        return type.IsValueType && !IsNullableValueType(type) ? name + "?" : MakeNullable(name);
    }

    private static string FormMemberName(IPropertySymbol prop, AttributeData[] attributes) =>
        attributes
            .Where(a => FormNameAttributes.Contains(AttributeName(a)))
            .Select(a => NamedString(a, "Name"))
            .FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? prop.Name;

    private static string AttributeName(AttributeData a) => a.AttributeClass?.ToDisplayString() ?? string.Empty;

    // Only [Required] carries over to a file or model argument; length/range/pattern constraints
    // describe the endpoint's value, not the McpFileArgument / mirror object the agent sends.
    private static string? RequiredOnly(string? constraints) =>
        constraints is not null && (constraints == "req" || constraints.StartsWith("req|", System.StringComparison.Ordinal))
            ? "req"
            : null;

    // [Description] on the model property, else its XML <summary>.
    private static string? PropertyDescription(IPropertySymbol prop)
    {
        foreach (var a in prop.GetAttributes())
        {
            if (AttributeName(a) == "System.ComponentModel.DescriptionAttribute" &&
                a.ConstructorArguments.Length > 0 && a.ConstructorArguments[0].Value is string s &&
                !string.IsNullOrWhiteSpace(s))
                return s;
        }

        var xml = prop.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var text = DocText.Render(XDocument.Parse(xml).Descendants("summary").FirstOrDefault());
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static string PascalCase(string name) =>
        name.Length == 0 ? "Argument" : char.ToUpperInvariant(name[0]) + name.Substring(1);
}
