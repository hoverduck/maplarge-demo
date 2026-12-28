using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TestProject.Models;
using TestProject.Services;

namespace TestProject.Controllers;

[ApiController]
[Route("api/[controller]")]
public class FilesController : ControllerBase
{
    private readonly FileBrowserService _fileService;
    private readonly FileBrowserConfig _config;
    private readonly ILogger<FilesController> _logger;

    public FilesController(FileBrowserService fileService, IOptions<FileBrowserConfig> config, ILogger<FilesController> logger)
    {
        _fileService = fileService;
        _config = config.Value;
        _logger = logger;
    }

    [HttpGet("browse")]
    public ActionResult<DirectoryInfoResult> Browse([FromQuery] string? path)
    {
        try
        {
            return _fileService.Browse(path);
        }
        catch (DirectoryNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("search")]
    public ActionResult<SearchResult> Search([FromQuery] string? query)
    {
        return _fileService.Search(query);
    }

    [HttpGet("download")]
    public IActionResult Download([FromQuery] string path, bool inline = false)
    {
        try
        {
            var stream = _fileService.Download(path);
            var fileName = Path.GetFileName(path.Replace('/', Path.DirectorySeparatorChar));
            if (inline)
            {
                var contentType = GetContentType(fileName);
                return new FileStreamResult(stream, contentType);
            }
            return File(stream, "application/octet-stream", fileName);
        }
        catch (FileNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("view")]
    public IActionResult View([FromQuery] string path)
    {
        return Download(path, inline: true);
    }

    private static string GetContentType(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".txt" => "text/plain",
            ".html" or ".htm" => "text/html",
            ".css" => "text/css",
            ".js" => "application/javascript",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".svg" => "image/svg+xml",
            ".webp" => "image/webp",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".md" => "text/markdown",
            _ => "application/octet-stream"
        };
    }

    [HttpPost("upload")]
    public IActionResult Upload([FromQuery] string? path, [FromForm] IFormFileCollection files)
    {
        if (files == null || files.Count == 0)
        {
            return BadRequest("No files provided.");
        }

        try
        {
            _fileService.ValidateUpload(files);
            foreach (var file in files)
            {
                _fileService.Upload(path, file.FileName, file.OpenReadStream());
            }
            return Ok(new { Count = files.Count, TotalSize = files.Sum(f => f.Length) });
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("delete")]
    public IActionResult Delete([FromQuery] string path)
    {
        try
        {
            _fileService.Delete(path);
            return NoContent();
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or InvalidOperationException)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpDelete("deletedir")]
    public IActionResult DeleteDirectory([FromQuery] string path)
    {
        try
        {
            _fileService.Delete(path);
            return NoContent();
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or InvalidOperationException)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("zip")]
    public IActionResult Zip([FromQuery] string? path)
    {
        try
        {
            var stream = _fileService.CreateZip(path);
            var zipName = string.IsNullOrWhiteSpace(path)
                ? "archive.zip"
                : $"{Path.GetFileName(path.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar))}.zip";
            return File(stream, "application/zip", zipName);
        }
        catch (DirectoryNotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("move")]
    public IActionResult Move([FromBody] MoveCopyRequest request)
    {
        try
        {
            _fileService.Move(request.Source, request.Destination);
            return NoContent();
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("copy")]
    public IActionResult Copy([FromBody] MoveCopyRequest request)
    {
        try
        {
            _fileService.Copy(request.Source, request.Destination);
            return NoContent();
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("mkdir")]
    public IActionResult Mkdir([FromQuery] string? path)
    {
        try
        {
            _fileService.CreateDirectory(path);
            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpGet("config")]
    public IActionResult Config()
    {
        return Ok(new
        {
            _config.MaxUploadFileCount,
            _config.MaxUploadFileSizeBytes,
            _config.AllowExtensions,
            DenyExtensions = _config.DenyExtensions.Distinct(StringComparer.OrdinalIgnoreCase),
            _config.RootDirectory
        });
    }

    [HttpGet("home")]
    public IActionResult HomeDirectory()
    {
        return Ok(new { path = _fileService.HomeDirectory });
    }
}
