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
    [InlineData("wrong-app")]
    [InlineData("missing-installer")]
    [InlineData("wrong-installer")]
    [InlineData("wrong-extension")]
    [InlineData("padded-installer")]
    public async Task PackagingMustValidateProductVersionsBeforeWritingAssets(string scenario)
    {
        using var workspace = new TempWorkspace();
        var executable = Path.Combine(AppContext.BaseDirectory, "StashBay.exe");
        var productVersion = FileVersionInfo.GetVersionInfo(executable).ProductVersion;
        Assert.NotNull(productVersion);
        var version = productVersion.Split('+')[0];
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        var tag = scenario == "wrong-app"
            ? (version == "99.9.9" ? "v99.9.8" : "v99.9.9")
            : "v" + version;
        foreach (var form in new[] { "", "-needs-dotnet10" })
        {
            var profile = Path.Combine(workspace.Root, "publish-x64" + form);
            Directory.CreateDirectory(profile);
            File.Copy(executable, Path.Combine(profile, "StashBay.exe"));
        }
        var outputDirectory = Path.Combine(workspace.Root, "output");
        var installer = Path.Combine(workspace.Root, scenario == "wrong-extension" ? "setup.msi" : "setup.exe");
        switch (scenario)
        {
            case "missing-installer":
                WritePe(installer, 0x14c);
                break;
            case "wrong-installer":
                var otherVersion = (version[0] == '9' ? '8' : '9') + version[1..];
                WritePaddedProductVersion(executable, installer, otherVersion, productVersion);
                break;
            case "padded-installer":
                // The normal local release flow packages the already-named installer in place.
                Directory.CreateDirectory(outputDirectory);
                installer = Path.Combine(outputDirectory, $"StashBay-{tag}-setup.exe");
                var fixture = executable;
                var fixtureVersion = productVersion;
                if (fixtureVersion.Length <= version.Length)
                {
                    // Builds without source-control metadata still have a dependency's PE version
                    // resource available. It is never executed; only its disposable copy is edited.
                    fixture = Path.Combine(AppContext.BaseDirectory, "Dapper.dll");
                    fixtureVersion = FileVersionInfo.GetVersionInfo(fixture).ProductVersion!;
                    Assert.True(fixtureVersion.Length > version.Length);
                }
                WritePaddedProductVersion(fixture, installer, version, fixtureVersion);
                break;
            default:
                File.Copy(executable, installer);
                break;
        }
        var installerBytes = File.ReadAllBytes(installer);
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "FileStash.sln")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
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
        if (scenario == "padded-installer")
        {
            Assert.True(process.ExitCode == 0, diagnostics);
            Assert.Equal(installerBytes, File.ReadAllBytes(installer));
            Assert.Equal(4, Directory.EnumerateFiles(outputDirectory).Count());
            Assert.True(File.Exists(Path.Combine(outputDirectory, "SHA256SUMS.txt")));
        }
        else
        {
            Assert.True(process.ExitCode != 0, "Packaging accepted an invalid installer or version. " + diagnostics);
            Assert.Contains(scenario == "wrong-extension" ? "Expected an EXE installer" : "Expected product version", diagnostics);
            Assert.Contains(scenario switch
            {
                "wrong-app" => "StashBay.exe",
                "wrong-extension" => "setup.msi",
                _ => "setup.exe"
            }, diagnostics);
            if (Directory.Exists(outputDirectory)) Assert.Empty(Directory.EnumerateFiles(outputDirectory));
        }
    }

    private static void WritePaddedProductVersion(string source, string destination, string version, string original)
    {
        // Inno's version strings retain padding. Reproduce that PE metadata
        // without needing Inno Setup on every build/test machine.
        Assert.True(original.Length >= version.Length, "PE fixture version is too short to pad");
        var bytes = File.ReadAllBytes(source);
        var pattern = Encoding.Unicode.GetBytes(original);
        var padded = version.PadRight(original.Length);
        var replacement = Encoding.Unicode.GetBytes(padded);
        var remaining = bytes.AsSpan();
        int offset;
        int replacements = 0;
        while ((offset = remaining.IndexOf(pattern)) >= 0)
        {
            replacement.CopyTo(remaining.Slice(offset, pattern.Length));
            remaining = remaining[(offset + pattern.Length)..];
            replacements++;
        }
        Assert.True(replacements > 0, "PE version resource text was not found");
        File.WriteAllBytes(destination, bytes);
        Assert.Equal(padded, FileVersionInfo.GetVersionInfo(destination).ProductVersion);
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
