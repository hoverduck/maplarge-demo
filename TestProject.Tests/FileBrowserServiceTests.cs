using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TestProject.Models;
using TestProject.Services;
using Xunit;

namespace TestProject.Tests;

public class FileBrowserServiceTests : IDisposable
{
    private readonly string _testRoot;

    public FileBrowserServiceTests()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testRoot))
                Directory.Delete(_testRoot, recursive: true);
        }
        catch { }
    }

    private FileBrowserService CreateService(FileBrowserConfig? config = null)
    {
        config ??= new FileBrowserConfig { RootDirectory = _testRoot };
        return new FileBrowserService(Options.Create(config), NullLogger<FileBrowserService>.Instance);
    }

    [Fact]
    public void Config_Defaults_AreCorrect()
    {
        var config = new FileBrowserConfig();
        Assert.Equal(Directory.GetCurrentDirectory(), config.RootDirectory);
        Assert.Equal(5001, config.Port);
        Assert.Empty(config.AllowExtensions);
        Assert.Equal(new[] { "exe", "msi", "bat", "cmd", "sh", "dll", "so", "dylib", "com" }, config.DenyExtensions);
        Assert.Equal(100L * 1024 * 1024, config.MaxUploadFileSizeBytes);
        Assert.Equal(5, config.MaxUploadFileCount);
    }

    [Fact]
    public void Constructor_CreatesRootDirectory_WhenMissing()
    {
        var path = Path.Combine(_testRoot, "MissingRoot");
        var config = new FileBrowserConfig { RootDirectory = path };
        var service = new FileBrowserService(Options.Create(config), NullLogger<FileBrowserService>.Instance);
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public void Browse_ReturnsEntries()
    {
        File.WriteAllText(Path.Combine(_testRoot, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(_testRoot, "folder"));

        var service = CreateService();
        var result = service.Browse(null);

        Assert.Equal(1, result.FileCount);
        Assert.Equal(1, result.FolderCount);
        Assert.Contains(result.Entries, e => e.Name == "a.txt" && !e.IsDirectory);
        Assert.Contains(result.Entries, e => e.Name == "folder" && e.IsDirectory);
    }

    [Fact]
    public void Browse_RejectsPathTraversal()
    {
        var service = CreateService();
        Assert.Throws<UnauthorizedAccessException>(() => service.Browse("../etc"));
    }

    [Fact]
    public void ValidateUpload_AllowsPermittedExtension_WhenAllowListEmpty()
    {
        var service = CreateService();
        var files = new List<TestFormFile>
        {
            new("report.pdf", new byte[100])
        };

        service.ValidateUpload(files);
    }

    [Fact]
    public void ValidateUpload_DeniesExecutableExtension_WhenAllowListEmpty()
    {
        var service = CreateService();
        var files = new List<TestFormFile>
        {
            new("app.exe", new byte[100])
        };

        var ex = Assert.Throws<InvalidOperationException>(() => service.ValidateUpload(files));
        Assert.Contains("disallowed extension", ex.Message);
    }

    [Fact]
    public void ValidateUpload_UsesAllowList_WhenProvided()
    {
        var service = CreateService(new FileBrowserConfig
        {
            RootDirectory = _testRoot,
            AllowExtensions = new List<string> { "txt" }
        });

        var allowed = new List<TestFormFile> { new("allowed.txt", new byte[100]) };
        service.ValidateUpload(allowed);

        var denied = new List<TestFormFile> { new("denied.pdf", new byte[100]) };
        var ex = Assert.Throws<InvalidOperationException>(() => service.ValidateUpload(denied));
        Assert.Contains("disallowed extension", ex.Message);
    }

    [Fact]
    public void ValidateUpload_DeniesWhenFileExceedsMaxSize()
    {
        var service = CreateService(new FileBrowserConfig
        {
            RootDirectory = _testRoot,
            MaxUploadFileSizeBytes = 10
        });

        var files = new List<TestFormFile> { new("big.txt", new byte[11]) };
        var ex = Assert.Throws<InvalidOperationException>(() => service.ValidateUpload(files));
        Assert.Contains("maximum size", ex.Message);
    }

    [Fact]
    public void ValidateUpload_DeniesWhenFileCountExceedsMax()
    {
        var service = CreateService(new FileBrowserConfig
        {
            RootDirectory = _testRoot,
            MaxUploadFileCount = 2
        });

        var files = new List<TestFormFile>
        {
            new("a.txt", new byte[1]),
            new("b.txt", new byte[1]),
            new("c.txt", new byte[1])
        };

        var ex = Assert.Throws<InvalidOperationException>(() => service.ValidateUpload(files));
        Assert.Contains("Maximum upload file count exceeded", ex.Message);
    }

    [Fact]
    public void Upload_WritesFile()
    {
        var service = CreateService();
        var bytes = new byte[] { 0x01, 0x02, 0x03 };
        using var stream = new MemoryStream(bytes);

        service.Upload(null, "uploaded.txt", stream);

        var path = Path.Combine(_testRoot, "uploaded.txt");
        Assert.True(File.Exists(path));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void Upload_DeniesDisallowedExtension()
    {
        var service = CreateService();
        using var stream = new MemoryStream(new byte[] { 0x01 });

        Assert.Throws<InvalidOperationException>(() => service.Upload(null, "malicious.exe", stream));
    }

    [Fact]
    public void Move_MovesFile()
    {
        File.WriteAllText(Path.Combine(_testRoot, "a.txt"), "a");
        var service = CreateService();

        service.Move("a.txt", "b.txt");

        Assert.False(File.Exists(Path.Combine(_testRoot, "a.txt")));
        Assert.True(File.Exists(Path.Combine(_testRoot, "b.txt")));
    }

    [Fact]
    public void Delete_DeletesFile()
    {
        File.WriteAllText(Path.Combine(_testRoot, "to-delete.txt"), "x");
        var service = CreateService();

        service.Delete("to-delete.txt");

        Assert.False(File.Exists(Path.Combine(_testRoot, "to-delete.txt")));
    }

    [Fact]
    public void Delete_EmptyDirectory_Succeeds()
    {
        Directory.CreateDirectory(Path.Combine(_testRoot, "empty-dir"));
        var service = CreateService();

        service.Delete("empty-dir");

        Assert.False(Directory.Exists(Path.Combine(_testRoot, "empty-dir")));
    }

    [Fact]
    public void Delete_NonEmptyDirectory_Throws()
    {
        var dir = Path.Combine(_testRoot, "non-empty-dir");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "file.txt"), "x");
        var service = CreateService();

        var ex = Assert.Throws<InvalidOperationException>(() => service.Delete("non-empty-dir"));
        Assert.Equal("Directory is not empty.", ex.Message);
        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public void Search_FindsMatches()
    {
        Directory.CreateDirectory(Path.Combine(_testRoot, "src"));
        File.WriteAllText(Path.Combine(_testRoot, "src", "alpha.txt"), "a");
        File.WriteAllText(Path.Combine(_testRoot, "beta.log"), "b");

        var service = CreateService();
        var result = service.Search("alpha");

        Assert.Single(result.Matches);
        Assert.Equal("alpha.txt", result.Matches[0].Name);
    }

    [Fact]
    public void Browse_ReturnsDirectorySize()
    {
        Directory.CreateDirectory(Path.Combine(_testRoot, "sub"));
        File.WriteAllText(Path.Combine(_testRoot, "a.txt"), "abc");
        File.WriteAllText(Path.Combine(_testRoot, "sub", "b.txt"), "defghi");

        var service = CreateService();
        var result = service.Browse(null);

        Assert.Equal(3 + 6, result.DirectorySize);
    }

    [Fact]
    public void Config_BindsAllowedIpRanges()
    {
        var config = new FileBrowserConfig
        {
            RootDirectory = _testRoot,
            AllowedIpRanges = new List<string> { "192.168.0.0/24", "10.0.0.1" }
        };

        Assert.Equal(new[] { "192.168.0.0/24", "10.0.0.1" }, config.AllowedIpRanges);
    }

    private class TestFormFile : Microsoft.AspNetCore.Http.IFormFile
    {
        private readonly byte[] _content;

        public TestFormFile(string fileName, byte[] content)
        {
            _content = content;
            FileName = fileName;
            Name = fileName;
            Length = content.Length;
        }

        public string ContentType => "application/octet-stream";
        public string ContentDisposition => $"form-data; name=\"{Name}\"; filename=\"{FileName}\"";
        public IHeaderDictionary Headers => new HeaderDictionary();
        public long Length { get; }
        public string Name { get; }
        public string FileName { get; }

        public void CopyTo(Stream target) => target.Write(_content, 0, _content.Length);

        public async Task CopyToAsync(Stream target, CancellationToken cancellationToken = default)
            => await target.WriteAsync(_content.AsMemory(0, _content.Length), cancellationToken);

        public Stream OpenReadStream() => new MemoryStream(_content);
    }
}
