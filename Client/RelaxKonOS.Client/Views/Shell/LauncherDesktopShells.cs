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
    public static Viewbox Line(string geometry, double size)
    {
        var path = new VectorPath { Data = StreamGeometry.Parse(geometry), StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
        ThemeResources.Bind(path, VectorPath.StrokeProperty, "TextPrimaryBrush");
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
