using System.Security;

namespace Ryadom.Core;

public sealed class StagedGroup
{
    public string RootPath { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsFolder { get; init; }
    public IReadOnlyList<SendSource> Files { get; init; } = Array.Empty<SendSource>();
    public long TotalSize { get; init; }
}

public sealed class StagingResult
{
    public List<StagedGroup> Groups { get; } = new();
    public List<string> Warnings { get; } = new();
}

public static class Stager
{
    public static StagingResult StagePaths(IEnumerable<string> paths)
    {
        var result = new StagingResult();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch
            {
                result.Warnings.Add($"Пропущен некорректный путь: {rawPath}");
                continue;
            }

            if (!seenRoots.Add(fullPath))
            {
                continue;
            }

            try
            {
                if (File.Exists(fullPath))
                {
                    var info = new FileInfo(fullPath);
                    var file = new SendSource(fullPath, info.Name, info.Length);
                    result.Groups.Add(new StagedGroup
                    {
                        RootPath = fullPath,
                        Name = info.Name,
                        IsFolder = false,
                        Files = new[] { file },
                        TotalSize = info.Length
                    });
                    continue;
                }

                if (Directory.Exists(fullPath))
                {
                    AddDirectory(result, fullPath);
                    continue;
                }

                result.Warnings.Add($"Не найдено: {Path.GetFileName(fullPath)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or PathTooLongException)
            {
                result.Warnings.Add($"Не удалось прочитать «{Path.GetFileName(fullPath)}»: {FriendlyError(ex)}");
            }
        }

        return result;
    }

    private static void AddDirectory(StagingResult result, string fullPath)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        var folderName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = "Диск";
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
            MatchType = MatchType.Simple
        };

        var sources = new List<SendSource>();
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(fullPath, "*", options))
        {
            var info = new FileInfo(file);
            var relative = Path.GetRelativePath(fullPath, file).Replace('\\', '/');
            sources.Add(new SendSource(file, $"{folderName}/{relative}", info.Length));
            total += info.Length;
        }

        if (sources.Count == 0)
        {
            result.Warnings.Add($"В папке «{folderName}» нет файлов — пустые папки не передаются.");
            return;
        }

        result.Groups.Add(new StagedGroup
        {
            RootPath = fullPath,
            Name = folderName,
            IsFolder = true,
            Files = sources,
            TotalSize = total
        });
    }

    private static string FriendlyError(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "нет доступа",
        DirectoryNotFoundException => "папка не найдена",
        PathTooLongException => "слишком длинный путь",
        _ => ex.Message
    };
}
