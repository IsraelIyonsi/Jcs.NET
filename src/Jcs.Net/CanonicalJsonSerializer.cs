using System.Text;
using System.Text.Json;

namespace Jcs.Net;

internal static class CanonicalJsonSerializer
{
    private const char BeginObject = '{';
    private const char EndObject = '}';
    private const char BeginArray = '[';
    private const char EndArray = ']';
    private const char NameSeparator = ':';
    private const char ValueSeparator = ',';
    private const string TrueLiteral = "true";
    private const string FalseLiteral = "false";
    private const string NullLiteral = "null";

    internal static void Serialize(StringBuilder builder, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                SerializeObject(builder, element);
                break;
            case JsonValueKind.Array:
                SerializeArray(builder, element);
                break;
            case JsonValueKind.String:
                JsonStringSerializer.Serialize(builder, ReadStringValue(element));
                break;
            case JsonValueKind.Number:
                builder.Append(EcmaScriptNumberFormatter.Format(ToFiniteDouble(element)));
                break;
            case JsonValueKind.True:
                builder.Append(TrueLiteral);
                break;
            case JsonValueKind.False:
                builder.Append(FalseLiteral);
                break;
            case JsonValueKind.Null:
                builder.Append(NullLiteral);
                break;
            default:
                throw new JcsException("An undefined JsonElement cannot be canonicalized.");
        }
    }

    private static void SerializeObject(StringBuilder builder, JsonElement element)
    {
        var properties = new List<(string Name, JsonElement Value)>();
        foreach (var property in element.EnumerateObject())
        {
            properties.Add((ReadPropertyName(property), property.Value));
        }

        properties.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        RejectDuplicateNames(properties);

        builder.Append(BeginObject);
        for (var index = 0; index < properties.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(ValueSeparator);
            }

            JsonStringSerializer.Serialize(builder, properties[index].Name);
            builder.Append(NameSeparator);
            Serialize(builder, properties[index].Value);
        }

        builder.Append(EndObject);
    }

    private static void SerializeArray(StringBuilder builder, JsonElement element)
    {
        builder.Append(BeginArray);
        var first = true;
        foreach (var item in element.EnumerateArray())
        {
            if (!first)
            {
                builder.Append(ValueSeparator);
            }

            first = false;
            Serialize(builder, item);
        }

        builder.Append(EndArray);
    }

    private static void RejectDuplicateNames(List<(string Name, JsonElement Value)> sortedProperties)
    {
        for (var index = 1; index < sortedProperties.Count; index++)
        {
            if (string.CompareOrdinal(sortedProperties[index - 1].Name, sortedProperties[index].Name) == 0)
            {
                throw new JcsException(
                    $"Duplicate object member name \"{sortedProperties[index].Name}\" violates I-JSON (RFC 8785 section 3.1).");
            }
        }
    }

    private static string ReadStringValue(JsonElement element)
    {
        try
        {
            return element.GetString()!;
        }
        catch (InvalidOperationException exception)
        {
            throw new JcsException(
                "String value contains an unpaired UTF-16 surrogate (RFC 8785 section 3.2.2.2).", exception);
        }
    }

    private static string ReadPropertyName(JsonProperty property)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException exception)
        {
            throw new JcsException(
                "Property name contains an unpaired UTF-16 surrogate (RFC 8785 section 3.2.2.2).", exception);
        }
    }

    private static double ToFiniteDouble(JsonElement element)
    {
        if (!element.TryGetDouble(out var value) || double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new JcsException(
                $"Number {element.GetRawText()} cannot be represented as an IEEE 754 double (RFC 8785 section 3.1).");
        }

        return value;
    }
}
