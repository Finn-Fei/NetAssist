namespace NetAssist.Models;

/// <summary>用户可保存的常用指令（名称 + 发送内容），随 config.json 持久化。</summary>
public sealed class PredefinedCommand
{
    public string Name { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;

    public override string ToString() =>
        string.IsNullOrWhiteSpace(Name) ? Content : Name;
}
