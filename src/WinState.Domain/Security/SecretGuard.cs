using System.Text.RegularExpressions;

namespace WinState.Domain.Security;

/// <summary>Границы публичных параметров, не универсальный DLP/secret scanner.</summary>
public static class SecretGuard
{
    private static readonly string[] Markers =
    [
        "PASSWORD", "PASSWD", "SECRET", "TOKEN", "APIKEY", "PRIVATEKEY",
        "CREDENTIAL", "CONNECTIONSTRING", "ACCESSKEY", "SESSIONKEY"
    ];
    private static readonly Regex EnvironmentReference = new(@"%([^%\r\n]+)%", RegexOptions.CultureInvariant);
    private static readonly Regex SensitiveValue = new(
        @"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----|\b(?:ghp_|gho_|ghu_|ghs_|ghr_|github_pat_)[A-Za-z0-9_]{20,}|\bhttps?://[^\s/@:]+:[^\s/@]+@",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsSensitiveName(string name)
    {
        var normalized = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return Markers.Any(marker => normalized.Contains(marker, StringComparison.Ordinal)) ||
            normalized is "AUTH" or "AUTHORIZATION";
    }

    public static bool LooksSensitiveValue(string value) => SensitiveValue.IsMatch(value);

    public static void RejectPublicValue(string name, string value)
    {
        if (IsSensitiveName(name) || LooksSensitiveValue(value))
            throw new InvalidDataException("Потенциально секретный публичный параметр. Используйте внешнюю ссылку secrets; значения не выводятся.");
    }

    public static void RejectSecretReferences(string value, IEnumerable<string>? knownNames = null)
    {
        foreach (Match match in EnvironmentReference.Matches(value))
        {
            var name = match.Groups[1].Value;
            if (IsSensitiveName(name) || (knownNames?.Contains(name, StringComparer.OrdinalIgnoreCase) ?? false))
                throw new InvalidDataException("Подстановка потенциального секрета в сохраняемый ресурс запрещена.");
        }
        if (LooksSensitiveValue(value))
            throw new InvalidDataException("Обнаружен формат потенциального секрета; значение не выводится.");
    }

    public static string ExpandEnvironmentPath(string value, IEnumerable<string>? knownNames = null)
    {
        RejectSecretReferences(value, knownNames);
        var expanded = Environment.ExpandEnvironmentVariables(value);
        RejectSecretReferences(expanded, knownNames);
        return expanded;
    }
}
