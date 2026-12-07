namespace WinState.Domain.Security;

/// <summary>Проверки путей до чтения/записи. Родительские каталоги должны контролироваться пользователем.</summary>
public static class SafePaths
{
    public static void RejectLinks(string path)
    {
        for (string? item = Path.GetFullPath(path); item is not null; item = Path.GetDirectoryName(item))
        {
            try
            {
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Символические ссылки, junctions и reparse points в пути запрещены.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    public static void RequireNew(string path)
    {
        RejectLinks(path);
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("Путь уже существует; перезапись запрещена.");
    }

    public static string ValidateArchivePath(string path)
    {
        path = path.Replace('\\', '/');
        if (path.Length is 0 or > 240)
            throw new InvalidDataException("Недопустимая длина пути архива.");
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length is 0 or > 120 || segment is "." or ".." ||
                segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.Any(c => char.IsControl(c) || c is ':' or '<' or '>' or '"' or '|' or '?' or '*' or '~'))
                throw new InvalidDataException("Недопустимый сегмент пути архива.");
            var stem = segment.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                 (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³')))
                throw new InvalidDataException("Зарезервированное имя Windows в архиве.");
        }
        return path;
    }
}
