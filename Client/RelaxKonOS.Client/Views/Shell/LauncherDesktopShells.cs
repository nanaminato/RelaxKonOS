using Avalonia.Reactive;
using RelaxKonOS.Core.Applications;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.ViewModels.Shell;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Shell;
using RelaxKonOS.WindowManager;
using RelaxKonOS.UI.Themes;
using VectorPath = Avalonia.Controls.Shapes.Path;

namespace RelaxKonOS.Client.Views.Shell;

public static class BuiltInShells
{
    public static readonly ShellDescriptor Windows = new("relaxkonos.windows-like", "Windows-like", "1.0.0", ShellSourceKind.BuiltIn, ShellCapabilities.All);
    public static readonly ShellDescriptor Macos = new("relaxkonos.macos-like", "macOS-like", "1.0.0", ShellSourceKind.BuiltIn, ShellCapabilities.All);
    public static readonly ShellDescriptor Ubuntu = new("relaxkonos.ubuntu-like", "Ubuntu-like", "1.0.0", ShellSourceKind.BuiltIn, ShellCapabilities.All);
    public static readonly IReadOnlyList<ShellDescriptor> All = [Windows, Macos, Ubuntu];
}

/// <summary>Shared vector controls for the built-in shell chrome.</summary>
internal static class ShellIconFactory
{
    public const string Desktop = "M3,4 H21 V16 H3 Z M12,16 V20 M8,20 H16";
    public const string Search = "M17,10 A7,7 0 1 1 3,10 A7,7 0 1 1 17,10 M15,15 L21,21";
    public const string Pin = "M14,3 L21,10 M15,4 L9,9 L6,9 L4,11 L13,20 L15,18 L15,15 L20,9 M8.5,15.5 L3,21";
    public const string Apps = "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z";
    public const string Settings = "M3,6 H7 M11,6 H21 M3,12 H14 M18,12 H21 M3,18 H7 M11,18 H21 "
        + "M11,6 A2,2 0 1 1 7,6 A2,2 0 1 1 11,6 M18,12 A2,2 0 1 1 14,12 A2,2 0 1 1 18,12 "
        + "M11,18 A2,2 0 1 1 7,18 A2,2 0 1 1 11,18";

    public static Viewbox Line(string geometry, double size, string resourceKey = "TextPrimaryBrush")
    {
        var path = new VectorPath { Data = StreamGeometry.Parse(geometry), StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
        ThemeResources.Bind(path, VectorPath.StrokeProperty, resourceKey);
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    public static Viewbox Power(string resourceKey, double size)
    {
        var icon = new VectorPath
        {
            Data = StreamGeometry.Parse("M 12,2 L 12,11 M 7.05,5.05 A 7,7 0 1 0 16.95,5.05"),
            StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round,
        };
        icon.Bind(VectorPath.StrokeProperty, icon.GetResourceObservable(resourceKey));
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(icon);
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }
}

internal static class TranslucentShellBrushConverter
{
    public static IBrush? ConvertBrush(object? value)
    {
        if (value is not ISolidColorBrush brush) return value as IBrush;
        var color = brush.Color;
        return new SolidColorBrush(Color.FromArgb((App.Services.GetService<DesktopDevicePreferences>()?.Value.HighContrast == true) ? (byte)255 : (byte)230, color.R, color.G, color.B));
    }
}
