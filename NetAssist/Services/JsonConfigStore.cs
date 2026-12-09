using System;
using System.IO;
using System.Text.Json;
using NetAssist.Models;

namespace NetAssist.Services;

/// <summary>JSON 文件实现的配置存储。读写失败一律回退/记录日志，不打扰用户操作。</summary>
public sealed class JsonConfigStore : IConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true
    };

    private readonly string _path;

    public JsonConfigStore(string? path = null) => _path = path ?? AppPaths.ConfigFile;

    public AppConfig Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new AppConfig();
            }

            var json = File.ReadAllText(_path);
            var config = JsonSerializer.Deserialize<AppConfig>(json, Options);
            return config ?? new AppConfig();
        }
        catch (Exception ex)
        {
            LogService.Error("读取配置失败，已使用默认配置", ex);
            return new AppConfig();
        }
    }

    public void Save(AppConfig config)
    {
        try
        {
            AppPaths.EnsureCreated();
            var json = JsonSerializer.Serialize(config, Options);
            // 原子写：先落 tmp，再 File.Move 替换原文件，避免中途崩溃留下截断文件
            var tmpPath = _path + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            LogService.Error("保存配置失败", ex);
        }
    }
}
