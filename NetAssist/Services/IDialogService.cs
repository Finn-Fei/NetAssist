using System.Threading.Tasks;

namespace NetAssist.Services;

/// <summary>需要窗口/平台能力的交互由该服务承担，让 ViewModel 与 Avalonia 平台 API 解耦。</summary>
public interface IDialogService
{
    /// <summary>
    /// 弹出保存对话框并写入文本。返回最终保存的文件名；用户取消时返回 null。
    /// </summary>
    Task<string?> SaveTextFileAsync(string suggestedFileName, string content);
}
