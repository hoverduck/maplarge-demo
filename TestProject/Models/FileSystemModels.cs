namespace TestProject.Models;

public class FileSystemEntry
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
    public DateTimeOffset Modified { get; set; }
    public long DirectorySize { get; set; }
}

public class DirectoryInfoResult
{
    public string CurrentPath { get; set; } = string.Empty;
    public IReadOnlyList<FileSystemEntry> Entries { get; set; } = Array.Empty<FileSystemEntry>();
    public int FileCount { get; set; }
    public int FolderCount { get; set; }
    public long TotalSize { get; set; }
    public long DirectorySize { get; set; }
}

public class SearchResult
{
    public string Query { get; set; } = string.Empty;
    public IReadOnlyList<FileSystemEntry> Matches { get; set; } = Array.Empty<FileSystemEntry>();
    public int FileCount { get; set; }
    public int FolderCount { get; set; }
    public long TotalSize { get; set; }
}

public class MoveCopyRequest
{
    public string Source { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
}
