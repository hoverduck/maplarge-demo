namespace TestProject.Models;

public class FileBrowserConfig
{
    public string RootDirectory { get; set; } = Directory.GetCurrentDirectory();
    public int Port { get; set; } = 5001;
    public List<string> AllowExtensions { get; set; } = new();
    public List<string> DenyExtensions { get; set; } = new() { "exe", "msi", "bat", "cmd", "sh", "dll", "so", "dylib", "com" };
    public long MaxUploadFileSizeBytes { get; set; } = 100 * 1024 * 1024;
    public int MaxUploadFileCount { get; set; } = 5;
    public List<string> AllowedIpRanges { get; set; } = new();
}
