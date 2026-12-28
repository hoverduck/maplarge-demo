using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using TestProject.Models;
using TestProject.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.Configure<FileBrowserConfig>(builder.Configuration.GetSection("FileBrowser"));
builder.Services.AddSingleton<FileBrowserService>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.Use(async (context, next) =>
{
    var config = context.RequestServices.GetRequiredService<IOptions<FileBrowserConfig>>().Value;
    if (config.AllowedIpRanges.Count > 0)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        var logger = context.RequestServices.GetRequiredService<ILogger<Program>>();
        logger.LogInformation("IP filter check: remote IP {RemoteIp}, allowed ranges: {Ranges}", remoteIp, config.AllowedIpRanges);

        if (remoteIp == null || !IsIpAllowed(remoteIp, config.AllowedIpRanges))
        {
            logger.LogWarning("IP filter denied request from {RemoteIp}", remoteIp);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync("Forbidden: IP address not allowed.");
            return;
        }
    }
    await next();
});

app.Use(async (context, next) =>
{
    if (IsUploadEndpoint(context))
    {
        var config = context.RequestServices.GetRequiredService<IOptions<FileBrowserConfig>>().Value;
        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature != null)
        {
            feature.MaxRequestBodySize = config.MaxUploadFileSizeBytes * config.MaxUploadFileCount;
        }
    }
    await next();
});

app.MapControllers();

var config = app.Services.GetRequiredService<IOptions<FileBrowserConfig>>().Value;
app.Urls.Add($"http://0.0.0.0:{config.Port}");
app.Run();

static bool IsUploadEndpoint(HttpContext context)
{
    return context.Request.Path.StartsWithSegments("/api/files/upload", StringComparison.OrdinalIgnoreCase)
        && string.Equals(context.Request.Method, "POST", StringComparison.OrdinalIgnoreCase);
}

static bool IsIpAllowed(IPAddress remoteIp, IReadOnlyList<string> allowedRanges)
{
    if (remoteIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
    {
        return false;
    }

    var remoteBytes = remoteIp.GetAddressBytes();
    var remoteAddress = BitConverter.ToUInt32(remoteBytes.Reverse().ToArray(), 0);

    foreach (var range in allowedRanges)
    {
        if (string.IsNullOrWhiteSpace(range))
        {
            continue;
        }

        var trimmed = range.Trim();
        if (IPAddress.TryParse(trimmed, out var exactIp) && exactIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            if (exactIp.GetAddressBytes().SequenceEqual(remoteBytes))
            {
                return true;
            }
            continue;
        }

        var cidrParts = trimmed.Split('/');
        if (cidrParts.Length == 2
            && IPAddress.TryParse(cidrParts[0], out var networkIp)
            && networkIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && int.TryParse(cidrParts[1], out var prefixLength)
            && prefixLength >= 0 && prefixLength <= 32)
        {
            var networkBytes = networkIp.GetAddressBytes();
            var networkAddress = BitConverter.ToUInt32(networkBytes.Reverse().ToArray(), 0);
            var mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);
            if ((remoteAddress & mask) == (networkAddress & mask))
            {
                return true;
            }
        }
    }

    return false;
}
