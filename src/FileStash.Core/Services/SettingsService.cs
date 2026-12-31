using System.Text.Json;
using System.Text.Json.Serialization;
using FileStash.Core.Abstractions;
using FileStash.Core.Models;
using FileStash.Core.Utils;

namespace FileStash.Core.Services;

/// <summary>读写 settings.json，缺字段用默认值。</summary>
public sealed class SettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _settingsPath;
    private bool _readFailed;

    public SettingsService(AppPaths paths)
    {
        _settingsPath = paths.SettingsPath;
        Current = new AppSettings();
    }

    public AppSettings Current { get; private set; }

    /// <summary>首次运行时接纳安装器已创建的启动项，不覆盖用户保存过的偏好。</summary>
    public void ImportStartupPreference(bool enabled, bool administrator = false)
    {
        if (!enabled || File.Exists(_settingsPath))
        {
            return;
        }

        Current.StartWithWindows = true;
        Current.StartWithWindowsAsAdministrator = administrator;
        Save(Current);
    }

    public void Load()
    {
        _readFailed = false;
        try
        {
            var json = File.ReadAllText(_settingsPath);
            Current = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? throw new JsonException();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            Current = new AppSettings();
        }
        catch (JsonException)
        {
            // 文件坏了：留一份现场，回退默认值，别让整个应用起不来
            TryBackupCorruptFile();
            Current = new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 关窗或切换视图会自动保存，锁释放后仍须先重新读取原配置。
            _readFailed = true;
            Current = new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_readFailed) throw new IOException("Cannot overwrite unreadable settings. Restart StashBay to reload.");

        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 原子写：先写临时文件再改名，避免写一半掉电留下半个 JSON
        var temporaryPath = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions));
            FileReplacement.MoveOverwritingWithRetry(temporaryPath, _settingsPath);
            Current = settings;
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            var backup = _settingsPath + ".corrupt";
            File.Move(_settingsPath, backup, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 留档失败不影响启动
        }
    }
}
