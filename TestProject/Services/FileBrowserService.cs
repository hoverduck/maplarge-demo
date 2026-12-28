using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using TestProject.Models;

namespace TestProject.Services;

public class FileBrowserService
{
    private readonly FileBrowserConfig _config;
    private readonly string _homeDirectory;
    private readonly ILogger<FileBrowserService> _logger;

    public FileBrowserService(IOptions<FileBrowserConfig> options, ILogger<FileBrowserService> logger)
    {
        _config = options.Value;
        _logger = logger;

        var configuredPath = _config.RootDirectory;
        _homeDirectory = string.IsNullOrWhiteSpace(configuredPath)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(configuredPath);

        if (!Directory.Exists(_homeDirectory))
        {
            Directory.CreateDirectory(_homeDirectory);
            _logger.LogInformation("Created home directory: {Home}", _homeDirectory);
        }
    }

    public string HomeDirectory => _homeDirectory;

    private string ResolvePath(string? relativePath)
    {
        var normalized = Normalize(relativePath);
        var fullPath = Path.GetFullPath(Path.Combine(_homeDirectory, normalized));
        if (!fullPath.StartsWith(_homeDirectory, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Path traversal is not allowed.");
        }
        return fullPath;
    }

    private static string Normalize(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return string.Empty;

        return relativePath.Trim().Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
    }

    private static string GetRelativePath(string fullPath, string basePath)
    {
        if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
        {
            var remainder = fullPath[basePath.Length..].TrimStart(Path.DirectorySeparatorChar);
            return remainder.Replace(Path.DirectorySeparatorChar, '/');
        }
        return fullPath.Replace(Path.DirectorySeparatorChar, '/');
    }

    private FileSystemEntry ToEntry(FileSystemInfo info)
    {
        var relativePath = GetRelativePath(info.FullName, _homeDirectory);
        return new FileSystemEntry
        {
            Name = info.Name,
            Path = relativePath,
            IsDirectory = info is DirectoryInfo,
            Size = info is FileInfo file ? file.Length : 0,
            Modified = info.LastWriteTimeUtc,
            DirectorySize = info is DirectoryInfo ? ComputeDirectorySize(info.FullName) : 0
        };
    }

    public DirectoryInfoResult Browse(string? relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"Directory not found: {relativePath}");
        }

        var directory = new DirectoryInfo(fullPath);
        var entries = directory.GetFileSystemInfos()
            .OrderBy(e => e is FileInfo ? 1 : 0)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToEntry)
            .ToList();

        return new DirectoryInfoResult
        {
            CurrentPath = GetRelativePath(fullPath, _homeDirectory),
            Entries = entries,
            FileCount = entries.Count(e => !e.IsDirectory),
            FolderCount = entries.Count(e => e.IsDirectory),
            TotalSize = entries.Where(e => !e.IsDirectory).Sum(e => e.Size),
            DirectorySize = ComputeDirectorySize(fullPath)
        };
    }

    private static long ComputeDirectorySize(string directoryPath)
    {
        long size = 0;
        foreach (var file in Directory.EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories))
        {
            try
            {
                size += new FileInfo(file).Length;
            }
            catch
            {
                // Skip files that cannot be accessed.
            }
        }
        return size;
    }

    public SearchResult Search(string? query)
    {
        var searchTerm = query?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(searchTerm))
        {
            return new SearchResult { Query = searchTerm };
        }

        var matches = new List<FileSystemEntry>();
        var root = new DirectoryInfo(_homeDirectory);
        SearchRecursive(root, searchTerm, matches);

        return new SearchResult
        {
            Query = searchTerm,
            Matches = matches.OrderBy(e => e.IsDirectory ? 0 : 1).ThenBy(e => e.Name).ToList(),
            FileCount = matches.Count(e => !e.IsDirectory),
            FolderCount = matches.Count(e => e.IsDirectory),
            TotalSize = matches.Where(e => !e.IsDirectory).Sum(e => e.Size)
        };
    }

    private void SearchRecursive(DirectoryInfo directory, string query, List<FileSystemEntry> matches)
    {
        foreach (var file in directory.EnumerateFiles())
        {
            if (file.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(ToEntry(file));
            }
        }

        foreach (var subdir in directory.EnumerateDirectories())
        {
            if (subdir.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(ToEntry(subdir));
            }
            try
            {
                SearchRecursive(subdir, query, matches);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning(ex, "Skipped inaccessible directory: {Dir}", subdir.FullName);
            }
        }
    }

    public Stream Download(string relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("File not found.", relativePath);
        }
        return File.OpenRead(fullPath);
    }

    public void ValidateUpload(IReadOnlyList<IFormFile> files)
    {
        if (files.Count > _config.MaxUploadFileCount)
        {
            throw new InvalidOperationException($"Maximum upload file count exceeded. Limit: {_config.MaxUploadFileCount}");
        }

        foreach (var file in files)
        {
            if (file.Length > _config.MaxUploadFileSizeBytes)
            {
                throw new InvalidOperationException($"File '{file.FileName}' exceeds maximum size of {_config.MaxUploadFileSizeBytes} bytes.");
            }

            if (!IsExtensionAllowed(file.FileName))
            {
                throw new InvalidOperationException($"File '{file.FileName}' has a disallowed extension.");
            }
        }
    }

    private bool IsExtensionAllowed(string fileName)
    {
        var extension = NormalizeExtension(Path.GetExtension(fileName));
        if (_config.AllowExtensions.Count > 0)
        {
            return _config.AllowExtensions.Any(e => NormalizeExtension(e) == extension);
        }
        return !_config.DenyExtensions.Any(e => NormalizeExtension(e) == extension);
    }

    private static string NormalizeExtension(string extension)
    {
        return extension.TrimStart('.').ToLowerInvariant();
    }

    public void Upload(string? relativePath, string fileName, Stream fileStream)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        if (!IsExtensionAllowed(fileName))
        {
            throw new InvalidOperationException($"File '{fileName}' has a disallowed extension.");
        }

        var targetDir = ResolvePath(relativePath);
        if (!Directory.Exists(targetDir))
        {
            throw new DirectoryNotFoundException($"Target directory not found: {relativePath}");
        }

        var targetFile = Path.Combine(targetDir, Path.GetFileName(fileName));
        if (File.Exists(targetFile))
        {
            File.Delete(targetFile);
        }

        using var output = File.Create(targetFile);
        fileStream.CopyTo(output);
    }

    public bool IsEmptyDirectory(string? relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (!Directory.Exists(fullPath))
        {
            return false;
        }
        return !Directory.EnumerateFileSystemEntries(fullPath).Any();
    }

    public void Delete(string relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
        else if (Directory.Exists(fullPath))
        {
            if (!IsEmptyDirectory(relativePath))
            {
                throw new InvalidOperationException("Directory is not empty.");
            }
            Directory.Delete(fullPath, recursive: false);
        }
        else
        {
            throw new FileNotFoundException("File or directory not found.", relativePath);
        }
    }

    public Stream CreateZip(string? relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"Directory not found: {relativePath}");
        }

        var zipStream = new MemoryStream();
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddDirectoryToZip(archive, fullPath, string.Empty);
        }
        zipStream.Position = 0;
        return zipStream;
    }

    private void AddDirectoryToZip(ZipArchive archive, string directoryPath, string entryPrefix)
    {
        foreach (var file in Directory.EnumerateFiles(directoryPath))
        {
            var entryName = string.IsNullOrEmpty(entryPrefix)
                ? Path.GetFileName(file)
                : $"{entryPrefix}/{Path.GetFileName(file)}";
            archive.CreateEntryFromFile(file, entryName.Replace(Path.DirectorySeparatorChar, '/'));
        }

        foreach (var subdir in Directory.EnumerateDirectories(directoryPath))
        {
            var subdirName = Path.GetFileName(subdir);
            var subdirPrefix = string.IsNullOrEmpty(entryPrefix)
                ? subdirName
                : $"{entryPrefix}/{subdirName}";
            AddDirectoryToZip(archive, subdir, subdirPrefix);
        }
    }

    public void Move(string source, string destination)
    {
        var sourcePath = ResolvePath(source);
        var destPath = ResolvePath(destination);
        if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source not found.", source);
        }

        if (File.Exists(sourcePath))
        {
            File.Move(sourcePath, destPath, overwrite: true);
        }
        else
        {
            Directory.Move(sourcePath, destPath);
        }
    }

    public void CreateDirectory(string? relativePath)
    {
        var fullPath = ResolvePath(relativePath);
        Directory.CreateDirectory(fullPath);
    }

    public void Copy(string source, string destination)
    {
        var sourcePath = ResolvePath(source);
        var destPath = ResolvePath(destination);
        if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source not found.", source);
        }

        if (File.Exists(sourcePath))
        {
            File.Copy(sourcePath, destPath, overwrite: true);
        }
        else
        {
            CopyDirectory(sourcePath, destPath);
        }
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }
        foreach (var subdir in Directory.GetDirectories(sourceDir))
        {
            var destSubdir = Path.Combine(destDir, Path.GetFileName(subdir));
            CopyDirectory(subdir, destSubdir);
        }
    }
}
