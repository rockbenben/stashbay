using System.Diagnostics;
using System.Text;

namespace FileStash.Core.Tests;

public sealed class ReleasePackagingTests
{
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    public async Task PackagingMustRejectExternalSqlite(string architectureWithSidecar)
    {
        using var workspace = new TempWorkspace();
        var packages = Path.Combine(workspace.Root, "packages");
        foreach (var architecture in new[] { "x64", "arm64" })
        {
            var expected = architecture == "x64" ? (ushort)0x8664 : (ushort)0xaa64;
            foreach (var form in new[] { "", "-needs-dotnet10" })
            {
                var profile = Path.Combine(packages, "publish-" + architecture + form);
                Directory.CreateDirectory(profile);
                WritePe(Path.Combine(profile, "StashBay.exe"), expected);
                if (form.Length > 0 && architecture == architectureWithSidecar)
                    WritePe(Path.Combine(profile, "e_sqlite3.dll"), expected);
            }
        }
        var installer = Path.Combine(workspace.Root, "setup.exe");
        WritePe(installer, 0x14c);
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "FileStash.sln")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        var start = new ProcessStartInfo("pwsh") { UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true };
        foreach (var argument in new[] { "-NoProfile", "-File", Path.Combine(repository.FullName, "tools", "package-release.ps1"),
            "-AppName", "StashBay", "-Tag", "v1.0.0", "-PublishRoot", packages, "-Installer", installer,
            "-OutputDirectory", Path.Combine(workspace.Root, "output"), "-SkipSmoke" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree:true); }
        var diagnostics = await output + await error;
        Assert.True(process.ExitCode != 0, "Packaging accepted an external SQLite DLL instead of a single EXE. " + diagnostics);
        Assert.Contains("e_sqlite3.dll", diagnostics);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(workspace.Root, "output"), "*.zip"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PackagingMustRejectWrongProductVersionBeforeWritingAssets(bool wrongApplicationVersion)
    {
        using var workspace = new TempWorkspace();
        var executable = Path.Combine(AppContext.BaseDirectory, "StashBay.exe");
        var productVersion = FileVersionInfo.GetVersionInfo(executable).ProductVersion;
        Assert.NotNull(productVersion);
        var version = productVersion.Split('+')[0];
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        var tag = wrongApplicationVersion
            ? (version == "99.9.9" ? "v99.9.8" : "v99.9.9")
            : "v" + version;
        foreach (var form in new[] { "", "-needs-dotnet10" })
        {
            var profile = Path.Combine(workspace.Root, "publish-x64" + form);
            Directory.CreateDirectory(profile);
            File.Copy(executable, Path.Combine(profile, "StashBay.exe"));
        }
        var installer = Path.Combine(workspace.Root, "setup.exe");
        if (wrongApplicationVersion)
            File.Copy(executable, installer);
        else
            WritePe(installer, 0x14c); // A PE missing the required ProductVersion metadata.
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "FileStash.sln")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        var outputDirectory = Path.Combine(workspace.Root, "output");
        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-File", Path.Combine(repository.FullName, "tools", "package-release.ps1"),
            "-AppName", "StashBay", "-Tag", tag, "-PublishRoot", workspace.Root, "-Installer", installer,
            "-OutputDirectory", outputDirectory, "-SkipArm64", "-SkipSmoke" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        var diagnostics = await output + await error;
        Assert.True(process.ExitCode != 0, "Packaging accepted incorrect product version. " + diagnostics);
        Assert.Contains("Expected product version", diagnostics);
        Assert.Contains(wrongApplicationVersion ? "StashBay.exe" : "setup.exe", diagnostics);
        Assert.Empty(Directory.EnumerateFiles(outputDirectory));
    }

    // Minimal PE headers exercise the inventory gate; real release smoke verifies embedded SQLite.
    private static void WritePe(string path, ushort machine)
    {
        using var file = File.Create(path);
        using var writer = new BinaryWriter(file, Encoding.UTF8);
        writer.Write((ushort)0x5a4d);
        file.Position=0x3c; writer.Write(0x80);
        file.Position=0x80; writer.Write(0x4550u); writer.Write(machine);
        file.SetLength(512);
    }
}
