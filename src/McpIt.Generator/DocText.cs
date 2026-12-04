using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace McpIt.Generator;

/// <summary>
/// Turns an XML doc comment element (<c>&lt;summary&gt;</c>, <c>&lt;param&gt;</c>, ...) into
/// the plain text an MCP client reads. <c>XElement.Value</c> alone drops self-closing
/// <c>&lt;see cref/&gt;</c> and <c>&lt;paramref/&gt;</c> and keeps the indentation of
/// continuation <c>///</c> lines (#20); this keeps their text and collapses whitespace.
/// </summary>
internal static class DocText
{
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// Plain text of <paramref name="element"/>: <c>&lt;see cref/&gt;</c> and
    /// <c>&lt;seealso cref/&gt;</c> become the referenced symbol's simple name (or the element's
    /// own text when it has some), <c>&lt;see langword/&gt;</c> the keyword,
    /// <c>&lt;see href/&gt;</c> the URL, <c>&lt;paramref/&gt;</c> and
    /// <c>&lt;typeparamref/&gt;</c> the name, and <c>&lt;para&gt;</c> a line break. Other
    /// whitespace runs become one space; lines are trimmed. Returns "" for null.
    /// </summary>
    public static string Render(XElement? element)
    {
        if (element is null) return string.Empty;
        var sb = new StringBuilder();
        AppendNodes(element, sb);

        var lines = sb.ToString()
            .Split('\n')
            .Select(l => Whitespace.Replace(l, " ").Trim())
            .Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    private static void AppendNodes(XElement element, StringBuilder sb)
    {
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text:
                    // Source line breaks are just whitespace; only <para> makes a line break.
                    sb.Append(Whitespace.Replace(text.Value, " "));
                    break;
                case XElement child:
                    AppendElement(child, sb);
                    break;
            }
        }
    }

    private static void AppendElement(XElement el, StringBuilder sb)
    {
        switch (el.Name.LocalName)
        {
            case "see":
            case "seealso":
                if (HasText(el)) { AppendNodes(el, sb); break; }
                var cref = el.Attribute("cref")?.Value;
                var langword = el.Attribute("langword")?.Value;
                var href = el.Attribute("href")?.Value;
                if (!string.IsNullOrWhiteSpace(cref)) sb.Append(CrefName(cref!));
                else if (!string.IsNullOrWhiteSpace(langword)) sb.Append(langword!.Trim());
                else if (!string.IsNullOrWhiteSpace(href)) sb.Append(href!.Trim());
                break;
            case "paramref":
            case "typeparamref":
                sb.Append(el.Attribute("name")?.Value.Trim());
                break;
            case "para":
            case "item":
            case "listheader":
                sb.Append('\n');
                AppendNodes(el, sb);
                sb.Append('\n');
                break;
            case "term":
            case "description":
                sb.Append(' ');
                AppendNodes(el, sb);
                sb.Append(' ');
                break;
            default:
                // <c>, <code>, <b>, <i>, unknown tags: keep their text.
                AppendNodes(el, sb);
                break;
        }
    }

    private static bool HasText(XElement el) =>
        el.Nodes().Any(n => n is XElement || (n is XText t && !string.IsNullOrWhiteSpace(t.Value)));

    // "T:Ns.Type`1", "M:Ns.Type.Method(System.Int32)", "F:Ns.Type.Field", "!:Unresolved.Name",
    // or a raw source cref ("Ns.Type{T}", "Method(int, string)") -> the simple name.
    private static string CrefName(string cref)
    {
        var s = cref.Trim();
        if (s.Length > 1 && s[1] == ':') s = s.Substring(2);
        s = CutAt(s, '(');
        s = CutAt(s, '{');
        s = CutAt(s, '<');
        s = CutAt(s, '`');
        var parts = s.Split('.').Where(p => p.Length > 0).ToArray();
        if (parts.Length == 0) return string.Empty;
        var last = parts[parts.Length - 1];
        // Constructors ("M:Ns.Type.#ctor") read best as the type's name.
        if ((last == "#ctor" || last == "#cctor") && parts.Length > 1) last = parts[parts.Length - 2];
        return last;
    }

    private static string CutAt(string s, char c)
    {
        var i = s.IndexOf(c);
        return i >= 0 ? s.Substring(0, i) : s;
    }
}
