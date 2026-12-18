using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NetAssist.Utils;

/// <summary>
/// 串口枚举结果的展示筛选。
/// macOS 上同一物理设备会出现 /dev/cu.X 与 /dev/tty.X 成对节点，
/// 且蓝牙/虚拟设备会制造噪音；默认优先 cu.*、USB 转串口关键词靠前，
/// 存在同名 cu 节点时隐藏对应的 tty 节点。需要完整列表时由 showAll 放开。
/// </summary>
public static class SerialPortCatalog
{
    private static readonly string[] UsbKeywords =
    {
        "usb", "serial", "usbmodem", "wch", "uart", "slab", "ftdi", "ch34", "cp210", "acm"
    };

    public static IReadOnlyList<string> Preferred(IEnumerable<string> names, bool showAll)
    {
        var all = names.Distinct(StringComparer.Ordinal).ToList();

        IEnumerable<string> filtered = all;
        if (!showAll)
        {
            var cuFileNames = new HashSet<string>(
                all.Select(FileNameOf).Where(n => n.StartsWith("cu.", StringComparison.Ordinal)),
                StringComparer.Ordinal);

            filtered = all.Where(name =>
            {
                var fileName = FileNameOf(name);
                if (fileName.StartsWith("tty.", StringComparison.Ordinal))
                {
                    // 存在配对的 cu.* 时隐藏 tty.*（cu 是呼出设备，打开不会等 carrier）
                    var pairedCu = "cu." + fileName.Substring(4);
                    return !cuFileNames.Contains(pairedCu);
                }

                return true;
            });
        }

        return filtered
            .OrderByDescending(IsUsbLike)
            .ThenBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    private static string FileNameOf(string fullOrName)
    {
        try
        {
            return Path.GetFileName(fullOrName);
        }
        catch
        {
            return fullOrName;
        }
    }

    private static bool IsUsbLike(string name)
    {
        var lower = name.ToLowerInvariant();
        return UsbKeywords.Any(lower.Contains);
    }
}
