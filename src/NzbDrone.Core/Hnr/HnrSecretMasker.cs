using System;
using System.Text.RegularExpressions;

namespace NzbDrone.Core.Hnr;

public static class HnrSecretMasker
{
    public const string MaskedValue = "********";

    private static readonly Regex SecretAssignment = new(
        @"(?i)\b(password|passkey|torrent_pass|authkey|pass|session|cookie|auth|uid|token)\s*=\s*([^\s;&""']+)",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public static string Mask(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? value : MaskedValue;
    }

    public static bool IsMasked(string value)
    {
        return string.Equals(value, MaskedValue, StringComparison.Ordinal);
    }

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        try
        {
            return SecretAssignment.Replace(text, m => m.Groups[1].Value + "=" + MaskedValue);
        }
        catch (RegexMatchTimeoutException)
        {
            return MaskedValue;
        }
    }
}
