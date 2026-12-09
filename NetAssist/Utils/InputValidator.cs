using System;
using System.Net;

namespace NetAssist.Utils;

/// <summary>用户输入校验，统一给出中文可读错误，避免把底层异常直接抛给界面。</summary>
public static class InputValidator
{
    public static int ParsePort(string? text, string fieldName)
    {
        if (!int.TryParse((text ?? string.Empty).Trim(), out var port))
        {
            throw new ArgumentException($"{fieldName}不是合法数字：\"{text}\"");
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentException($"{fieldName}必须在 1-65535 之间（当前 {port}）");
        }

        return port;
    }

    public static IPAddress ParseIp(string? text, string fieldName)
    {
        var value = (text ?? string.Empty).Trim();
        if (!IPAddress.TryParse(value, out var address))
        {
            throw new ArgumentException($"{fieldName}格式错误：\"{value}\"");
        }

        return address;
    }
}
