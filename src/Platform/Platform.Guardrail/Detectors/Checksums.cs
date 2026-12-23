namespace Platform.Guardrail.Detectors;

/// <summary>
/// Check-digit validations that turn digit patterns into high-precision findings.
/// </summary>
public static class Checksums
{
    /// <summary>
    /// Luhn (mod 10) check used by payment card numbers.
    /// </summary>
    /// <param name="digits">Digits only.</param>
    /// <returns><c>true</c> when the check digit is valid.</returns>
    public static bool Luhn(ReadOnlySpan<char> digits)
    {
        var sum = 0;
        var doubleIt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (d is < 0 or > 9) return false;
            if (doubleIt)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }

            sum += d;
            doubleIt = !doubleIt;
        }

        return digits.Length > 0 && sum % 10 == 0;
    }

    /// <summary>
    /// ABA routing number check: 3·(d1+d4+d7) + 7·(d2+d5+d8) + (d3+d6+d9) ≡ 0 (mod 10).
    /// </summary>
    /// <param name="digits">Nine digits.</param>
    /// <returns><c>true</c> when valid.</returns>
    public static bool AbaRouting(ReadOnlySpan<char> digits)
    {
        if (digits.Length != 9) return false;
        int[] weights = [3, 7, 1];
        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            var d = digits[i] - '0';
            if (d is < 0 or > 9) return false;
            sum += d * weights[i % 3];
        }

        return sum % 10 == 0 && !digits.SequenceEqual("000000000");
    }

    /// <summary>
    /// IBAN check (ISO 13616): move the first four characters to the end, convert letters to numbers, mod 97 = 1.
    /// </summary>
    /// <param name="iban">IBAN without spaces, upper case.</param>
    /// <returns><c>true</c> when valid.</returns>
    public static bool Iban(ReadOnlySpan<char> iban)
    {
        if (iban.Length is < 15 or > 34 || !char.IsAsciiLetterUpper(iban[0]) || !char.IsAsciiLetterUpper(iban[1])) return false;

        var remainder = 0;
        foreach (var c in string.Concat(iban[4..], iban[..4]))
        {
            if (char.IsAsciiDigit(c))
            {
                remainder = ((remainder * 10) + (c - '0')) % 97;
            }
            else if (char.IsAsciiLetterUpper(c))
            {
                var value = c - 'A' + 10;
                remainder = ((remainder * 100) + value) % 97;
            }
            else
            {
                return false;
            }
        }

        return remainder == 1;
    }

    /// <summary>
    /// US social security number structure: area not 000, 666 or 900–999; group not 00; serial not 0000.
    /// </summary>
    /// <param name="area">Area (3 digits).</param>
    /// <param name="group">Group (2 digits).</param>
    /// <param name="serial">Serial (4 digits).</param>
    /// <returns><c>true</c> when the number is structurally valid.</returns>
    public static bool Ssn(ReadOnlySpan<char> area, ReadOnlySpan<char> group, ReadOnlySpan<char> serial) =>
        area is not "000" and not "666" && area[0] != '9' && group is not "00" && serial is not "0000";

    /// <summary>
    /// US individual taxpayer identification number structure: nine digits starting with 9, the fourth and fifth digits
    /// in 50–65, 70–88, 90–92 or 94–99.
    /// </summary>
    /// <param name="digits">Digits only.</param>
    /// <returns><c>true</c> when the number is structurally valid.</returns>
    public static bool Itin(ReadOnlySpan<char> digits) =>
        digits.Length == 9
        && digits[0] == '9'
        && int.TryParse(digits[3..5], out var group)
        && group is (>= 50 and <= 65) or (>= 70 and <= 88) or (>= 90 and <= 92) or (>= 94 and <= 99);

    /// <summary>
    /// US employer identification number structure: nine digits whose two-digit prefix is one the IRS assigns (00, 07–09,
    /// 17–19, 28, 29, 49, 69, 70, 78, 79, 89, 96 and 97 are never issued) and whose serial is not all zeros.
    /// </summary>
    /// <param name="digits">Digits only.</param>
    /// <returns><c>true</c> when the number is structurally valid.</returns>
    public static bool Ein(ReadOnlySpan<char> digits) =>
        digits.Length == 9
        && int.TryParse(digits[..2], out var prefix)
        && prefix is not (0 or 7 or 8 or 9 or 17 or 18 or 19 or 28 or 29 or 49 or 69 or 70 or 78 or 79 or 89 or 96 or 97)
        && digits[2..] is not "0000000";
}
