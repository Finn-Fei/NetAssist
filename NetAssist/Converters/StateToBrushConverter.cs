using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using NetAssist.Models;

namespace NetAssist.Converters;

/// <summary>把连接状态映射为状态指示灯颜色。</summary>
public class StateToBrushConverter : IValueConverter
{
    private static readonly IBrush Green = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    private static readonly IBrush Orange = new SolidColorBrush(Color.FromRgb(0xE3, 0x8B, 0x00));
    private static readonly IBrush Red = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
    private static readonly IBrush Gray = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            ConnectionState.Connected or ConnectionState.Listening => Green,
            ConnectionState.Connecting => Orange,
            ConnectionState.Error => Red,
            _ => Gray
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
