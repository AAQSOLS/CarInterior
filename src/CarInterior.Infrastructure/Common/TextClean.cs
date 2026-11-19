using System.Text;
using System.Text.RegularExpressions;

namespace CarInterior.Infrastructure.Common;

/// <summary>Input cleaning shared by all public endpoints (ports <c>clean_</c> / <c>pkMobile_</c> from the Apps Script backend).</summary>
public static partial class TextClean
{
    /// <summary>Single-line field: control characters and newlines removed, whitespace collapsed, trimmed, length-capped.</summary>
    public static string Line(string? value, int maxLen)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(Math.Min(value.Length, maxLen + 16));
        foreach (var ch in value)
        {
            if (char.IsControl(ch) || ch == (char)0x2028 || ch == (char)0x2029) sb.Append(' ');
            else sb.Append(ch);
        }
        var s = MultiSpace().Replace(sb.ToString(), " ").Trim();
        if (s.Length > maxLen) s = s[..maxLen].TrimEnd();
        return s;
    }

    /// <summary>Pakistani mobile: digits only, must match <c>^03\d{9}$</c>; otherwise empty.</summary>
    public static string PkMobile(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        return PkMobileRegex().IsMatch(digits) ? digits : "";
    }

    /// <summary>Phone masked for logs: <c>03xx…67</c>. Never log a full number.</summary>
    public static string MaskPhone(string? phone) =>
        string.IsNullOrEmpty(phone) || phone.Length < 4 ? "***" : phone[..2] + "xx…" + phone[^2..];

    public static bool IsEmail(string value) => EmailRegex().IsMatch(value);

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpace();

    [GeneratedRegex(@"^03\d{9}$")]
    private static partial Regex PkMobileRegex();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();
}
