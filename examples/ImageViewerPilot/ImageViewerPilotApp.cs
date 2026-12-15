using RelaxKonOS.App.ImageViewer;
using RelaxKonOS.Core.Applications;

namespace RelaxKonOS.Examples.ImageViewerPilot;

/// <summary>Third-party example of the SDK file-opening and window contracts.</summary>
public sealed class ImageViewerPilotApp : ImageViewerApp
{
    public override ApplicationManifest Manifest { get; }

    public ImageViewerPilotApp()
    {
        Manifest = base.Manifest with
        {
            Id = new AppId("com.relaxkonos.example.image-viewer"),
            DisplayName = "Image Viewer Pilot",
            Version = "0.1.17-dev",
            LocalizedMetadata = new Dictionary<string, ApplicationLocalizedMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["en-US"] = new("Image Viewer Pilot", "Preview images from the file manager."),
                ["zh-CN"] = new("图像查看器预览版", "预览文件管理器中的图片。"),
                ["ja-JP"] = new("画像ビューアー プレビュー版", "ファイル マネージャーから画像をプレビューします。"),
            }
        };
    }

    protected override string? TitleOverride(string language, string? path)
    {
        var name = Manifest.ToInfo().GetLocalizedMetadata(language).DisplayName;
        return string.IsNullOrWhiteSpace(path) ? name : $"{Path.GetFileName(path)} · {name}";
    }
}
