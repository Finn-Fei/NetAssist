using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace NetAssist.Services;

/// <summary>
/// 基于主窗口 StorageProvider 的对话框实现。
/// ViewModel 只依赖 <see cref="IDialogService"/>，不再出现 Window / StorageProvider 引用。
/// </summary>
public sealed class StorageDialogService : IDialogService
{
    public async Task<string?> SaveTextFileAsync(string suggestedFileName, string content)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return null;
        }

        if (desktop.MainWindow is not { } window)
        {
            return null;
        }

        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存接收数据",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "log",
            FileTypeChoices = new List<FilePickerFileType>
            {
                new("日志/文本") { Patterns = new[] { "*.log", "*.txt" } }
            }
        });

        if (file == null)
        {
            return null;
        }

        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream, Encoding.UTF8);
        await writer.WriteAsync(content);
        // 返回完整本地路径：旧实现只返回文件名，调用方无法定位实际保存位置，也无法做"另存"。
        return file.Path?.LocalPath ?? file.Name;
    }
}
