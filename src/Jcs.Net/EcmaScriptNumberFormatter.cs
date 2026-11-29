using System.Numerics;
using System.Text;

namespace Jcs.Net;

// Serialises a double exactly as ECMAScript's Number-to-String algorithm does
// (RFC 8785 section 3.2.2.3, which defers to ECMA-262). The shortest round-trippable
// decimal is computed here with exact BigInteger arithmetic using the Steele & White /
// Burger & Dybvig "Dragon" free-format algorithm. It deliberately does NOT call the
// runtime's double.ToString("R"/"G17"/default): the shortest-round-trip output of those
// is runtime-dependent and .NET 10 emits a non-round-trippable 16-digit form for some
// values where .NET 8 and V8 emit the correct 17-digit form, which would break the
// byte-exact canonicalisation guarantee. This implementation is runtime-independent and
// is verified byte-for-byte against the V8-generated es6 number test vectors on every
// target framework.
internal static class EcmaScriptNumberFormatter
{
    private const string Zero = "0";
    private const char DecimalPoint = '.';
    private const char ZeroDigit = '0';
    private const char MinusSign = '-';
    private const char PlusSign = '+';
    private const char EcmaScriptExponentMarker = 'e';
    private const int MaxPlainNotationExponent = 21;
    private const int MinPlainNotationExponent = -6;

    private const int MantissaBitCount = 52;
    private const ulong MantissaBitMask = (1UL << MantissaBitCount) - 1UL;
    private const ulong ImplicitMantissaBit = 1UL << MantissaBitCount;
    private const int ExponentBitMask = 0x7FF;
    private const int SubnormalExponent = -1074;
    private const int NormalExponentBias = 1075;
    private const int DecimalRadix = 10;
    private const int MaxSingleDigit = 9;

    internal static string Format(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new JcsException(
                "NaN and Infinity cannot be represented in JSON (RFC 8785 section 3.2.2.3).");
        }

        if (value == 0d)
        {
            return Zero;
        }

        var (digits, pointPosition) = DecomposeShortestRoundTrip(Math.Abs(value));
        var formatted = ComposeEcmaScriptNotation(digits, pointPosition);
        return value < 0d ? MinusSign + formatted : formatted;
    }

    // Returns the shortest significant-digit string and the position of the decimal point
    // relative to the start of those digits (number of digits to the left of the point),
    // such that the magnitude equals digits x 10^(pointPosition - digits.Length).
    private static (string Digits, int PointPosition) DecomposeShortestRoundTrip(double magnitude)
    {
        var bits = (ulong)BitConverter.DoubleToInt64Bits(magnitude);
        var biasedExponent = (int)((bits >> MantissaBitCount) & (ulong)ExponentBitMask);
        var mantissaBits = bits & MantissaBitMask;

        BigInteger significand;
        int binaryExponent;
        if (biasedExponent == 0)
        {
            significand = mantissaBits;
            binaryExponent = SubnormalExponent;
        }
        else
        {
            significand = mantissaBits | ImplicitMantissaBit;
            binaryExponent = biasedExponent - NormalExponentBias;
        }

        var significandIsEven = significand.IsEven;
        var lowerBoundaryIsCloser = mantissaBits == 0 && biasedExponent > 1;

        BigInteger numerator, denominator, boundaryHigh, boundaryLow;
        if (binaryExponent >= 0)
        {
            var scale = BigInteger.One << binaryExponent;
            if (!lowerBoundaryIsCloser)
            {
                numerator = significand * scale * 2;
                denominator = 2;
                boundaryHigh = scale;
                boundaryLow = scale;
            }
            else
            {
                numerator = significand * scale * 4;
                denominator = 4;
                boundaryHigh = scale * 2;
                boundaryLow = scale;
            }
        }
        else
        {
            if (!lowerBoundaryIsCloser)
            {
                numerator = significand * 2;
                denominator = BigInteger.One << (1 - binaryExponent);
                boundaryHigh = 1;
                boundaryLow = 1;
            }
            else
            {
                numerator = significand * 4;
                denominator = BigInteger.One << (2 - binaryExponent);
                boundaryHigh = 2;
                boundaryLow = 1;
            }
        }

        var pointPosition = 0;
        while (IsAtOrAboveHighBoundary(numerator + boundaryHigh, denominator, significandIsEven))
        {
            denominator *= DecimalRadix;
            pointPosition++;
        }

        while (IsBelowHighBoundary((numerator + boundaryHigh) * DecimalRadix, denominator, significandIsEven))
        {
            numerator *= DecimalRadix;
            boundaryHigh *= DecimalRadix;
            boundaryLow *= DecimalRadix;
            pointPosition--;
        }

        var digits = new StringBuilder();
        while (true)
        {
            numerator *= DecimalRadix;
            boundaryHigh *= DecimalRadix;
            boundaryLow *= DecimalRadix;
            var digit = (int)BigInteger.DivRem(numerator, denominator, out numerator);

            var belowLow = significandIsEven ? numerator <= boundaryLow : numerator < boundaryLow;
            var aboveHigh = IsAtOrAboveHighBoundary(numerator + boundaryHigh, denominator, significandIsEven);

            if (!belowLow && !aboveHigh)
            {
                digits.Append((char)(ZeroDigit + digit));
                continue;
            }

            var finalDigit = ResolveFinalDigit(digit, belowLow, aboveHigh, numerator, denominator);
            AppendFinalDigit(digits, finalDigit, ref pointPosition);
            break;
        }

        TrimTrailingZeros(digits);
        return (digits.ToString(), pointPosition);
    }

    private static bool IsAtOrAboveHighBoundary(BigInteger scaledValue, BigInteger denominator, bool inclusive) =>
        inclusive ? scaledValue >= denominator : scaledValue > denominator;

    private static bool IsBelowHighBoundary(BigInteger scaledValue, BigInteger denominator, bool inclusive) =>
        inclusive ? scaledValue <= denominator : scaledValue < denominator;

    private static int ResolveFinalDigit(int digit, bool belowLow, bool aboveHigh, BigInteger remainder, BigInteger denominator)
    {
        if (belowLow && !aboveHigh)
        {
            return digit;
        }

        if (aboveHigh && !belowLow)
        {
            return digit + 1;
        }

        var comparison = (remainder * 2).CompareTo(denominator);
        if (comparison < 0)
        {
            return digit;
        }

        if (comparison > 0)
        {
            return digit + 1;
        }

        return digit % 2 == 0 ? digit : digit + 1;
    }

    private static void AppendFinalDigit(StringBuilder digits, int finalDigit, ref int pointPosition)
    {
        if (finalDigit <= MaxSingleDigit)
        {
            digits.Append((char)(ZeroDigit + finalDigit));
            return;
        }

        var carryIndex = digits.Length - 1;
        while (carryIndex >= 0 && digits[carryIndex] == ZeroDigit + MaxSingleDigit)
        {
            digits[carryIndex] = ZeroDigit;
            carryIndex--;
        }

        if (carryIndex >= 0)
        {
            digits[carryIndex]++;
        }
        else
        {
            digits.Insert(0, (char)(ZeroDigit + 1));
            pointPosition++;
        }
    }

    private static void TrimTrailingZeros(StringBuilder digits)
    {
        while (digits.Length > 1 && digits[digits.Length - 1] == ZeroDigit)
        {
            digits.Length--;
        }
    }

    private static string ComposeEcmaScriptNotation(string digits, int pointPosition)
    {
        if (digits.Length <= pointPosition && pointPosition <= MaxPlainNotationExponent)
        {
            return digits + new string(ZeroDigit, pointPosition - digits.Length);
        }

        if (0 < pointPosition && pointPosition <= MaxPlainNotationExponent)
        {
            return digits[..pointPosition] + DecimalPoint + digits[pointPosition..];
        }

        if (MinPlainNotationExponent < pointPosition && pointPosition <= 0)
        {
            return Zero + DecimalPoint + new string(ZeroDigit, -pointPosition) + digits;
        }

        return ComposeExponentialNotation(digits, pointPosition);
    }

    private static string ComposeExponentialNotation(string digits, int pointPosition)
    {
        var builder = new StringBuilder(digits.Length + 8);
        builder.Append(digits[0]);
        if (digits.Length > 1)
        {
            builder.Append(DecimalPoint).Append(digits, 1, digits.Length - 1);
        }

        var exponent = pointPosition - 1;
        builder.Append(EcmaScriptExponentMarker)
               .Append(exponent >= 0 ? PlusSign : MinusSign)
               .Append(Math.Abs(exponent));
        return builder.ToString();
    }
}
