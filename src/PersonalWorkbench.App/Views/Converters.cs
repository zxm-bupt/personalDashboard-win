using System.Windows;
using System.Windows.Data;
using PersonalWorkbench.Core.Models;
using Wpf.Ui.Controls;

namespace PersonalWorkbench.App.Views;

/// <summary>
/// 资源类型 → Fluent 图标。不用 Unicode 符号（▤ ▣ ↗）：它们在 Windows 上走字体回退，
/// 大小和基线跟正文对不齐。
/// </summary>
public sealed class ResourceSymbolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        (value as string) switch
        {
            ResourceKinds.File => SymbolRegular.Document24,
            ResourceKinds.App => SymbolRegular.Apps24,
            _ => SymbolRegular.Globe24,
        };

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>false → 显示。用于空列表提示文字。</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is true ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
