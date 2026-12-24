using RoslynRules.Models;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace RoslynRules.Xml;

/// <summary>
/// Reads the values of a rule or workflow. A value that is missing gets its default. A value that is there but
/// cannot be read is an error: guessing could, for example, switch on a rule that was switched off.
/// </summary>
internal static class XmlValues
{
    public static Guid Id(this XElement element) => element.Attribute("Id").Read(ParseGuid) ?? Guid.NewGuid();

    public static RuleVersion Version(this XElement element)
        => element.Attribute("Version").Read(RuleVersion.Parse) ?? new RuleVersion(1, 0, 0);

    public static DateTime Date(this XElement element, string name)
        => element.Attribute(name).Read(v => DateTime.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)) ?? DateTime.UtcNow;

    public static bool IsActive(this XElement element) => element.Attribute("IsActive").Read(ParseBoolean) ?? true;

    public static int Priority(this XElement element)
        => element.Attribute("Priority").Read(v => int.Parse(v, NumberStyles.Integer, CultureInfo.InvariantCulture)) ?? 0;

    /// <summary>Reads the text of an element, or null when there is none.</summary>
    public static string? Text(this XElement element, string name) => element.Element(name)?.Value;

    /// <summary>Reads an id from an element. An empty element means that there is none.</summary>
    public static Guid? OptionalId(this XElement element, string name) => element.Element(name).Read(ParseGuid);

    /// <summary>Reads a number of seconds from an element. An empty element means that there is none.</summary>
    public static TimeSpan? Seconds(this XElement element, string name)
        => element.Element(name).Read(v => TimeSpan.FromSeconds(double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)));

    private static Guid ParseGuid(string value) => Guid.Parse(value);

    // XML knows 0 and 1 as well. Files written by hand or by .NET can contain "True".
    private static bool ParseBoolean(string value) => bool.TryParse(value, out var result) ? result : XmlConvert.ToBoolean(value);

    private static T? Read<T>(this XElement? element, Func<string, T> parse) where T : struct
        => string.IsNullOrWhiteSpace(element?.Value) ? null : Read(element, element.Name, element.Value, element.Parent, parse);

    private static T? Read<T>(this XAttribute? attribute, Func<string, T> parse) where T : struct
        => attribute is null ? null : Read(attribute, attribute.Name, attribute.Value, attribute.Parent, parse);

    private static T Read<T>(XObject source, XName name, string value, XElement? owner, Func<string, T> parse)
    {
        try
        {
            return parse(value.Trim());
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            var description = owner?.Element("Description")?.Value;
            var position = source is IXmlLineInfo line && line.HasLineInfo() ? $" on line {line.LineNumber}" : "";
            throw new FormatException(
                $"'{value}' is not a valid {name.LocalName} for the {owner?.Name.LocalName} '{description}' (Id: {owner?.Attribute("Id")?.Value}){position}.", ex);
        }
    }
}
