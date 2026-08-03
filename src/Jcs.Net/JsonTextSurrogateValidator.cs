namespace Jcs.Net;

internal static class JsonTextSurrogateValidator
{
    private const char QuotationMark = '"';
    private const char ReverseSolidus = '\\';
    private const char UnicodeEscapeMarker = 'u';
    private const int UnicodeEscapeHexDigits = 4;
    private const int HexRadix = 16;

    internal static void Validate(string json)
    {
        ValidateLiteralCodeUnits(json);
        ValidateEscapedCodeUnits(json);
    }

    private static void ValidateLiteralCodeUnits(string json)
    {
        var pendingHighSurrogate = false;
        foreach (var codeUnit in json)
        {
            CheckPairing(ref pendingHighSurrogate, codeUnit);
        }

        if (pendingHighSurrogate)
        {
            throw UnpairedSurrogate();
        }
    }

    private static void ValidateEscapedCodeUnits(string json)
    {
        var index = 0;
        while (index < json.Length)
        {
            if (json[index] == QuotationMark)
            {
                index = ScanString(json, index + 1);
            }
            else
            {
                index++;
            }
        }
    }

    private static int ScanString(string json, int start)
    {
        var index = start;
        var pendingHighSurrogate = false;
        while (index < json.Length)
        {
            var current = json[index];
            if (current == ReverseSolidus)
            {
                if (!TryReadEscape(json, ref index, out var decoded))
                {
                    return json.Length;
                }

                CheckPairing(ref pendingHighSurrogate, decoded);
            }
            else if (current == QuotationMark)
            {
                if (pendingHighSurrogate)
                {
                    throw UnpairedSurrogate();
                }

                return index + 1;
            }
            else
            {
                CheckPairing(ref pendingHighSurrogate, current);
                index++;
            }
        }

        return json.Length;
    }

    private static bool TryReadEscape(string json, ref int index, out char decoded)
    {
        decoded = default;
        if (index + 1 >= json.Length)
        {
            return false;
        }

        if (json[index + 1] != UnicodeEscapeMarker)
        {
            decoded = json[index + 1];
            index += 2;
            return true;
        }

        var hexStart = index + 2;
        if (hexStart + UnicodeEscapeHexDigits > json.Length)
        {
            return false;
        }

        var codeUnit = 0;
        for (var offset = 0; offset < UnicodeEscapeHexDigits; offset++)
        {
            var digit = HexDigitValue(json[hexStart + offset]);
            if (digit < 0)
            {
                return false;
            }

            codeUnit = codeUnit * HexRadix + digit;
        }

        decoded = (char)codeUnit;
        index = hexStart + UnicodeEscapeHexDigits;
        return true;
    }

    private static void CheckPairing(ref bool pendingHighSurrogate, char codeUnit)
    {
        if (pendingHighSurrogate)
        {
            if (!char.IsLowSurrogate(codeUnit))
            {
                throw UnpairedSurrogate();
            }

            pendingHighSurrogate = false;
            return;
        }

        if (char.IsHighSurrogate(codeUnit))
        {
            pendingHighSurrogate = true;
        }
        else if (char.IsLowSurrogate(codeUnit))
        {
            throw UnpairedSurrogate();
        }
    }

    private static int HexDigitValue(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'a' and <= 'f' => character - 'a' + 10,
        >= 'A' and <= 'F' => character - 'A' + 10,
        _ => -1
    };

    private static JcsException UnpairedSurrogate() =>
        new("Unpaired UTF-16 surrogate in string data (RFC 8785 section 3.2.2.2).");
}
