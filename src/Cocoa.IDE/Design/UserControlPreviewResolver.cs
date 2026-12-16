using System;
using System.Collections.Generic;
using System.IO;

namespace Cocoa.IDE.Design;

/// <summary>
/// 设计器中 UserControl 实例的只读合成预览数据源：
/// 发现项目内 UserControl，读取配对 `.Design.co` 并按文件时间戳缓存（文件变化后自动重读）。
/// </summary>
public sealed class UserControlPreviewResolver
{
    private sealed record CacheEntry(long LastWriteTicks, long Length, DesignDocument Document);

    private readonly string? _designFilePath;
    private readonly Dictionary<string, UserControlSupport.UserControlInfo> _infos =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _names = new();
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public UserControlPreviewResolver(string? designFilePath)
    {
        _designFilePath = designFilePath;
        RefreshDiscovery();
    }

    /// <summary>重新扫描项目中的 UserControl（新增/删除/重命名后调用）。</summary>
    public void RefreshDiscovery()
    {
        _infos.Clear();
        _names.Clear();
        foreach (var info in UserControlSupport.Discover(_designFilePath))
        {
            if (_infos.ContainsKey(info.Name)) continue;
            _infos[info.Name] = info;
            _names.Add(info.Name);
        }
    }

    /// <summary>当前发现的项目内 UserControl 名称列表。</summary>
    public IReadOnlyList<string> Names => _names;

    /// <summary>按类名读取 UserControl 的 `.Design.co`；文件不存在/解析失败时返回 null。</summary>
    public DesignDocument? Resolve(string? customType)
    {
        if (string.IsNullOrWhiteSpace(customType)) return null;
        var name = customType.Trim();
        if (!_infos.TryGetValue(name, out var info)) return null;

        try
        {
            var file = new FileInfo(info.DesignPath);
            if (!file.Exists)
            {
                _cache.Remove(name);
                return null;
            }

            var ticks = file.LastWriteTimeUtc.Ticks;
            var length = file.Length;
            if (_cache.TryGetValue(name, out var cached) &&
                cached.LastWriteTicks == ticks && cached.Length == length)
            {
                return cached.Document;
            }

            var text = File.ReadAllText(info.DesignPath);
            var doc = DesignCodec.Read(text, _names);
            doc.IsUserControl = true;
            if (string.IsNullOrWhiteSpace(doc.ClassName))
                doc.ClassName = info.Name;
            _cache[name] = new CacheEntry(ticks, length, doc);
            return doc;
        }
        catch
        {
            _cache.Remove(name);
            return null;
        }
    }
}
