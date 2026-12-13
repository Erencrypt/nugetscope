using System.Xml;
using System.Xml.Linq;

namespace NugetScope.Core.Updates;

/// <summary>Inserts one package item while preserving the rest of the project's text and line endings.</summary>
public static class ProjectFilePackageAdder
{
    public static string Add(string text, string itemName, string packageId, string? version)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            throw new PackageUpdateException($"The file is not valid XML: {ex.Message}", ex);
        }

        XElement root = document.Root ?? throw new PackageUpdateException("The project file has no root element.");
        XNamespace ns = root.Name.Namespace;
        XElement item = new(ns + itemName, new XAttribute("Include", packageId));
        if (version is not null)
        {
            item.Add(new XAttribute("Version", version));
        }

        string itemText = item.ToString(SaveOptions.DisableFormatting);
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        XElement? group = root.Elements(ns + "ItemGroup")
            .FirstOrDefault(candidate => candidate.Elements().Any(element => element.Name.LocalName == itemName));
        group ??= root.Elements(ns + "ItemGroup").FirstOrDefault();

        if (group is not null)
        {
            XElement? template = group.Elements().FirstOrDefault();
            string indent = template is not null ? Indentation(text, template) : "    ";
            int closingTag = text.IndexOf("</" + group.Name.LocalName, Offset(text, group), StringComparison.Ordinal);
            if (closingTag < 0)
            {
                throw new PackageUpdateException($"Could not find the closing {group.Name.LocalName} tag safely.");
            }

            int lineStart = text.LastIndexOf('\n', closingTag);
            lineStart = lineStart < 0 ? 0 : lineStart + 1;
            string prefix = text[lineStart..closingTag];
            string updated;
            if (prefix.Any(character => !char.IsWhiteSpace(character)))
            {
                lineStart = closingTag;
                updated = text.Insert(lineStart, itemText + newline + indent);
            }
            else
            {
                updated = text.Insert(lineStart, indent + itemText + newline);
            }

            Validate(updated);
            return updated;
        }

        if (root.IsEmpty)
        {
            int rootStart = Offset(text, root);
            int rootTagEnd = text.IndexOf('>', rootStart);
            int slash = rootTagEnd < 0 ? -1 : text.LastIndexOf('/', rootTagEnd);
            if (slash < rootStart || text[(slash + 1)..rootTagEnd].Any(character => !char.IsWhiteSpace(character)))
            {
                throw new PackageUpdateException("Could not expand the self-closing project element safely.");
            }

            int selfClosingLineStart = text.LastIndexOf('\n', rootStart);
            selfClosingLineStart = selfClosingLineStart < 0 ? 0 : selfClosingLineStart + 1;
            string selfClosingRootIndent = new(text[selfClosingLineStart..rootStart].TakeWhile(char.IsWhiteSpace).ToArray());
            string openingTag = text[rootStart..slash].TrimEnd() + ">";
            string groupIndent = selfClosingRootIndent + "  ";
            string itemIndent = groupIndent + "  ";
            string expanded = text[..rootStart]
                + openingTag + newline
                + groupIndent + "<ItemGroup>" + newline
                + itemIndent + itemText + newline
                + groupIndent + "</ItemGroup>" + newline
                + selfClosingRootIndent + $"</{root.Name.LocalName}>"
                + text[(rootTagEnd + 1)..];
            Validate(expanded);
            return expanded;
        }

        int rootClose = text.LastIndexOf("</" + root.Name.LocalName, StringComparison.Ordinal);
        if (rootClose < 0)
        {
            throw new PackageUpdateException($"Could not find the closing {root.Name.LocalName} tag safely.");
        }

        int rootLineStart = text.LastIndexOf('\n', rootClose);
        rootLineStart = rootLineStart < 0 ? 0 : rootLineStart + 1;
        string rootIndent = text[rootLineStart..rootClose];
        if (rootIndent.Any(character => !char.IsWhiteSpace(character)))
        {
            rootLineStart = rootClose;
            rootIndent = "";
        }

        string childIndent = rootIndent + "  ";
        string addition = $"{childIndent}<ItemGroup>{newline}{childIndent}  {itemText}{newline}{childIndent}</ItemGroup>{newline}";
        string withGroup = text.Insert(rootLineStart, addition);
        Validate(withGroup);
        return withGroup;
    }

    private static void Validate(string text)
    {
        try
        {
            _ = XDocument.Parse(text);
        }
        catch (XmlException ex)
        {
            throw new PackageUpdateException($"Could not add a package item without changing the XML structure: {ex.Message}", ex);
        }
    }

    private static string Indentation(string text, XElement element)
    {
        int offset = Offset(text, element);
        int lineStart = text.LastIndexOf('\n', offset);
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        return new string(text[lineStart..offset].TakeWhile(char.IsWhiteSpace).ToArray());
    }

    private static int Offset(string text, IXmlLineInfo lineInfo)
    {
        int offset = 0;
        for (int line = 1; line < lineInfo.LineNumber; line++)
        {
            offset = text.IndexOf('\n', offset) + 1;
        }

        return offset + lineInfo.LinePosition - 1;
    }
}
