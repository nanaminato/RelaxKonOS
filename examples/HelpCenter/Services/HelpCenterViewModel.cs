using System.ComponentModel;

namespace RelaxKonOS.Examples.HelpCenter.Services;

public sealed class HelpCenterViewModel : INotifyPropertyChanged
{
    private readonly HelpContentCatalog _catalog;
    private LocalizedHelpContent _content;
    private HelpDocument? _currentDocument;
    private string _status = string.Empty;

    public HelpCenterViewModel(HelpContentCatalog catalog, string systemLanguage)
    {
        _catalog = catalog;
        _content = catalog.ResolveLanguage(systemLanguage);
        _currentDocument = _content.Documents.Values.FirstOrDefault();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<HelpLanguage> Languages => _catalog.Languages;
    public IReadOnlyList<HelpTreeNode> Tree => _content.Tree;
    public HelpLanguage SelectedLanguage => new(_content.Code, _content.DisplayName);
    public HelpDocument? CurrentDocument => _currentDocument;
    public string Status => _status;
    public HelpLabels Labels => _content.Code switch
    {
        "zh-CN" => new("帮助中心", "目录", "返回正文", "搜索指南", "清除搜索", "没有匹配的指南", "指南语言", "找不到此指南"),
        "ja-JP" => new("ヘルプセンター", "目次", "本文に戻る", "ガイドを検索", "検索をクリア", "該当するガイドはありません", "ガイドの言語", "ガイドが見つかりません"),
        _ => new("Help Center", "Contents", "Back to guide", "Search guides", "Clear search", "No matching guides", "Guide language", "Guide not found"),
    };

    public IReadOnlyList<HelpTreeNode> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Tree;
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var phrase = string.Join(' ', terms);
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return _content.Documents.Values
            .Where(doc => terms.All(term => doc.Title.Contains(term, comparison)))
            .OrderByDescending(doc => doc.Title.Equals(phrase, comparison))
            .ThenByDescending(doc => doc.Title.StartsWith(phrase, comparison))
            .ThenByDescending(doc => doc.Title.Contains(phrase, comparison))
            .Select(doc => new HelpTreeNode(doc.Title, doc, [])).ToArray();
    }

    public void SelectLanguage(string requestedLanguage)
    {
        var next = _catalog.ResolveLanguage(requestedLanguage);
        if (ReferenceEquals(_content, next)) return;
        var previousRoute = _currentDocument?.Route;
        _content = next;
        _currentDocument = previousRoute is not null && _content.Routes.TryGetValue(previousRoute, out var translated)
            ? translated
            : _content.Documents.Values.FirstOrDefault();
        _status = string.Empty;
        Notify(nameof(Labels));
        Notify(nameof(Tree));
        Notify(nameof(SelectedLanguage));
        Notify(nameof(CurrentDocument));
        Notify(nameof(Status));
    }

    public void Open(HelpDocument document)
    {
        _currentDocument = document;
        _status = string.Empty;
        Notify(nameof(CurrentDocument));
        Notify(nameof(Status));
    }

    public void Navigate(Uri uri)
    {
        var query = ParseQuery(uri.Query);
        if (query.TryGetValue("lang", out var language) || query.TryGetValue("language", out language))
            SelectLanguage(language);

        var route = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
        if (_content.Routes.TryGetValue(route, out var document))
        {
            Open(document);
            return;
        }

        _status = Labels.Unavailable;
        Notify(nameof(Status));
    }

    private static IReadOnlyDictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.IndexOf('=');
            if (split < 1) continue;
            values[Uri.UnescapeDataString(part[..split])] = Uri.UnescapeDataString(part[(split + 1)..]);
        }
        return values;
    }

    private void Notify(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}


public sealed record HelpLabels(string Title, string Contents, string Read, string Search, string ClearSearch, string NoMatches,
    string Language, string Unavailable);
