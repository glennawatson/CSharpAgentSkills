#:property TargetFramework=net11.0

using System.Diagnostics;

// Builds every file-based app under the skills folder, so a broken example fails CI.
// A file-based app is a .cs file that declares #:package, #:property or #:sdk directives.
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30));
var token = cancellation.Token;
var root = args is [var folder] ? folder : "skills";
var failed = new List<string>();
var built = 0;
foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    if (!await IsFileBasedAppAsync(file, token))
    {
        continue;
    }

    built++;
    Console.WriteLine($"::group::{file}");
    var start = new ProcessStartInfo("dotnet") { ArgumentList = { "build", file, "--nologo", "-v", "q" } };
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet.");
    await process.WaitForExitAsync(token);
    Console.WriteLine("::endgroup::");
    if (process.ExitCode != 0)
    {
        failed.Add(file);
        Console.WriteLine($"::error file={file}::The file-based app did not build.");
    }
}

Console.WriteLine($"Built {built - failed.Count} of {built} file-based apps.");
return failed.Count == 0 ? 0 : 1;

static async Task<bool> IsFileBasedAppAsync(string file, CancellationToken token)
{
    await foreach (var line in File.ReadLinesAsync(file, token))
    {
        if (line.StartsWith("#:package ", StringComparison.Ordinal)
            || line.StartsWith("#:property ", StringComparison.Ordinal)
            || line.StartsWith("#:sdk ", StringComparison.Ordinal))
        {
            return true;
        }
    }

    return false;
}
