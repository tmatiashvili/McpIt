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
//     Since #30 nested objects may hold files ("Attachment.File", via a nested mirror class) and
//     collections of objects are sent with indexed names ("Items[0].Name", "Items[0].File").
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
        IParameterSymbol p, string typeName, string route, string? description, string? constraints, EndpointKind endpointKind)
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

        // (#33) A value parsed from one string is a string field, sent verbatim.
        var stringType = StringArgumentType(p, endpointKind);
        if (stringType is not null || IsSimpleScalar(p.Type) || IsSimpleCollection(p.Type) || !IsComplex(p.Type))
        {
            var (fieldType, fieldDefault) = StringOptionality(
                Optionality(p, stringType ?? typeName, ParameterSource.Form, route), stringType);
            return new ParameterModel(p.Name, fieldType, ParameterSource.Form, description, constraints, fieldDefault,
                FormParts: new EquatableArray<FormPart>(new[] { new FormPart(FormPartKind.Field, key, string.Empty) }),
                StringBound: stringType is not null);
        }

        // A [FromForm] model: MVC creates it even when no key is present, so the argument is
        // optional unless explicitly required (as for [FromQuery] objects, #15). Without an explicit
        // name MVC falls back to the empty prefix, so members are sent under their own names.
        var className = PascalCase(p.Name) + "Form";
        var required = IsExplicitlyRequired(p);
        var (modelType, modelDefault) = required ? (className, (string?)null) : (className + "?", "null");
        var rootOp = required ? "." : "?.";
        var keyPrefix = hasExplicitName ? explicitName + "." : string.Empty;

        var classes = new List<FormMirrorClass>();
        var parts = new List<FormPart>();
        var properties = MirrorMembers(p.Type, rootOp, keyPrefix, depth: 0,
            new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), className, parts, classes, endpointKind);

        return new ParameterModel(p.Name, modelType, ParameterSource.Form, description,
            RequiredOnly(constraints), modelDefault,
            FormParts: new EquatableArray<FormPart>(parts.ToArray()),
            FormModelClass: className,
            FormModelProperties: new EquatableArray<FormModelProperty>(properties.ToArray()),
            FormNestedClasses: classes.Count == 0 ? default : new EquatableArray<FormMirrorClass>(classes.ToArray()));
    }

    // The members of a generated mirror class for a [FromForm] object at nesting depth `depth`
    // (0 = the argument), and the parts they are sent as. `accessOp` is the member-access operator
    // from the object ("." or "?."), `keyPrefix` the part-name prefix ("", "Parent.", ".").
    //   - IFormFile / file collections  -> McpFileArgument(/[])         (file parts)
    //   - simple values / collections   -> the same type, nullable      (fields)
    //   - nested object without files   -> its own type                 ("Parent.Child" fields)
    //   - nested object with files      -> a nested mirror class        ("Parent.File" file parts, #30)
    //   - collection of objects         -> its own type, or an array of
    //                                      item mirrors when it has files ("Items[0].Name", #30)
    // Objects and collection items count as one nesting level each, up to MaxFlattenDepth.
    private static List<FormModelProperty> MirrorMembers(ITypeSymbol type, string accessOp, string keyPrefix, int depth,
        HashSet<ITypeSymbol> visiting, string className, List<FormPart> parts, List<FormMirrorClass> classes,
        EndpointKind kind)
    {
        type = UnwrapNullable(type);
        var properties = new List<FormModelProperty>();
        if (!visiting.Add(type)) return properties;

        foreach (var (prop, attributes) in BindableProperties(type, asParameters: false))
        {
            if (attributes.Any(a => NonFormMemberAttributes.Contains(AttributeName(a)))) continue;

            var memberKey = keyPrefix + FormMemberName(prop, attributes);
            var access = accessOp + Identifier(prop.Name);
            var memberRequired = attributes.Any(a => AttributeName(a) is RequiredAttributeFqn or BindRequiredAttributeFqn)
                || (prop.Type.IsReferenceType && prop.NullableAnnotation == NullableAnnotation.NotAnnotated);
            var memberDescription = PropertyDescription(prop);
            var memberConstraints = ExtractConstraints(prop);
            var nested = depth + 1 < MaxFlattenDepth;
            var nullable = memberRequired ? string.Empty : "?";

            string memberType;
            if (FileKind(prop.Type) is { } memberKind)
            {
                memberType = FileArgumentTypeFor(memberKind) + nullable;
                memberConstraints = RequiredOnly(memberConstraints);
                parts.Add(new FormPart(memberKind, memberKey, access));
            }
            else if (MemberStringType(prop.Type, kind, memberRequired) is { } stringMember)
            {
                // (#33) Parsed from one string by the type itself (TryParse, IParsable<T>, a
                // TypeConverter on controllers): a string (string[] for a collection) field, sent
                // verbatim under the member's form name.
                memberType = stringMember;
                parts.Add(new FormPart(FormPartKind.Field, memberKey, access));
            }
            else if (IsSimpleScalar(prop.Type) || IsSimpleCollection(prop.Type))
            {
                memberType = MemberType(prop.Type, memberRequired);
                parts.Add(new FormPart(FormPartKind.Field, memberKey, access));
            }
            else if (nested && IsFormObject(prop.Type))
            {
                if (NeedsMirror(prop.Type, visiting, kind))
                {
                    // A nested object holding files gets its own mirror class (#30).
                    var nestedClass = className + PascalCase(prop.Name);
                    var nestedProps = MirrorMembers(prop.Type, access + "?.", memberKey + ".", depth + 1, visiting,
                        nestedClass, parts, classes, kind);
                    classes.Add(new FormMirrorClass(nestedClass, new EquatableArray<FormModelProperty>(nestedProps.ToArray())));
                    memberType = nestedClass + nullable;
                    memberConstraints = RequiredOnly(memberConstraints);
                }
                else
                {
                    // Without files it keeps its own type in the schema and is sent as "Parent.Child" fields.
                    memberType = MemberType(prop.Type, memberRequired);
                    FlattenForm(prop.Type, access + "?.", memberKey + ".", depth + 1, visiting, parts);
                }
            }
            else if (nested && FormCollectionItem(prop.Type) is { } item)
            {
                var itemParts = new List<FormPart>();
                if (NeedsMirror(item, visiting, kind))
                {
                    var itemClass = className + PascalCase(prop.Name) + "Item";
                    var itemProps = MirrorMembers(item, ".", ".", depth + 1, visiting, itemClass, itemParts, classes, kind);
                    classes.Add(new FormMirrorClass(itemClass, new EquatableArray<FormModelProperty>(itemProps.ToArray())));
                    memberType = itemClass + "[]" + nullable;
                    memberConstraints = RequiredOnly(memberConstraints);
                }
                else
                {
                    memberType = MemberType(prop.Type, memberRequired);
                    FlattenForm(item, ".", ".", depth + 1, visiting, itemParts);
                }
                parts.Add(new FormPart(FormPartKind.Items, memberKey, access,
                    new EquatableArray<FormPart>(itemParts.ToArray())));
            }
            else
            {
                continue;
            }

            properties.Add(new FormModelProperty(Identifier(prop.Name), memberType, memberDescription,
                memberConstraints, memberRequired));
        }

        visiting.Remove(type);
        return properties;
    }

    // Members of a nested [FromForm] object kept with its own type (no files), as MVC names them:
    // "Parent.Child" fields, and "Parent.Items[0].Name" for collections of objects (#30).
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
            {
                parts.Add(new FormPart(FormPartKind.Field, key, access));
            }
            else if (depth + 1 < MaxFlattenDepth && IsFormObject(prop.Type))
            {
                FlattenForm(prop.Type, access + "?.", key + ".", depth + 1, visiting, parts);
            }
            else if (depth + 1 < MaxFlattenDepth && FormCollectionItem(prop.Type) is { } item)
            {
                var itemParts = new List<FormPart>();
                FlattenForm(item, ".", ".", depth + 1, visiting, itemParts);
                parts.Add(new FormPart(FormPartKind.Items, key, access, new EquatableArray<FormPart>(itemParts.ToArray())));
            }
        }

        visiting.Remove(type);
    }

    // A class (not a collection, not an interface) bound member by member.
    private static bool IsFormObject(ITypeSymbol type)
    {
        type = UnwrapNullable(type);
        if (type.TypeKind != TypeKind.Class || !IsComplex(type)) return false;
        return !type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
    }

    // The item type of T[], List<T>, IEnumerable<T>, ... when T is a form object (#30); null otherwise.
    private static ITypeSymbol? FormCollectionItem(ITypeSymbol type)
    {
        type = UnwrapNullable(type);
        if (type.SpecialType == SpecialType.System_String) return null;
        ITypeSymbol? element = null;
        if (type is IArrayTypeSymbol { Rank: 1 } array)
        {
            element = array.ElementType;
        }
        else if (type is INamedTypeSymbol named)
        {
            var enumerable = named.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                ? named
                : named.AllInterfaces.FirstOrDefault(i =>
                    i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
            element = enumerable?.TypeArguments[0];
        }
        return element is not null && FileKind(element) is null && IsFormObject(element) ? element : null;
    }

    // Whether a form object has file members or (#33) members parsed from one string, up to
    // MaxFlattenDepth levels down. Such an object is mirrored, so no IFormFile reaches the schema
    // and a parsed member is a string the agent writes in its text form.
    private static bool NeedsMirror(ITypeSymbol type, HashSet<ITypeSymbol> visiting, EndpointKind kind) =>
        ContainsFileOrParsed(type, depth: 0, new HashSet<ITypeSymbol>(visiting, SymbolEqualityComparer.Default), kind);

    private static bool ContainsFileOrParsed(ITypeSymbol type, int depth, HashSet<ITypeSymbol> visiting, EndpointKind kind)
    {
        type = UnwrapNullable(type);
        if (depth >= MaxFlattenDepth || !visiting.Add(type)) return false;
        foreach (var (prop, _) in BindableProperties(type, asParameters: false))
        {
            if (FileKind(prop.Type) is not null) return true;
            if (MemberStringType(prop.Type, kind, required: true) is not null) return true;
            var inner = IsFormObject(prop.Type) ? prop.Type : FormCollectionItem(prop.Type);
            if (inner is not null && ContainsFileOrParsed(inner, depth + 1, visiting, kind)) return true;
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
