using System.ComponentModel;

namespace RelaxKonOS.Examples.HelpCenter.Services;

public sealed class HelpCenterViewModel : INotifyPropertyChanged
{
    private readonly HelpContentCatalog _catalog;
    private LocalizedHelpContent _content;
    private HelpDocument? _currentDocument;
    private readonly List<HelpDocument> _history = [];
    private int _position = -1;
    private string _status = string.Empty;

    public HelpCenterViewModel(HelpContentCatalog catalog, string systemLanguage)
    {
        _catalog = catalog;
        _content = catalog.ResolveLanguage(systemLanguage);
        _currentDocument = _content.Documents.Values.FirstOrDefault();
        ResetHistory();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<HelpLanguage> Languages => _catalog.Languages;
    public IReadOnlyList<HelpTreeNode> Tree => _content.Tree;
    public HelpLanguage SelectedLanguage => new(_content.Code, _content.DisplayName);
    public HelpDocument? CurrentDocument => _currentDocument;
    public string Status => _status;
    public HelpLabels Labels => _content.Code switch
    {
        "zh-CN" => new("帮助中心", "目录", "返回正文", "搜索指南", "清除搜索", "没有匹配的指南", "指南语言", "找不到此指南", "后退", "前进", "上一处匹配", "下一处匹配", "复制代码", "已复制", "复制失败", "本文章节"),
        "ja-JP" => new("ヘルプセンター", "目次", "本文に戻る", "ガイドを検索", "検索をクリア", "該当するガイドはありません", "ガイドの言語", "ガイドが見つかりません", "戻る", "進む", "前の一致箇所", "次の一致箇所", "コードをコピー", "コピー済み", "コピー失敗", "この記事の見出し"),
        _ => new("Help Center", "Contents", "Back to guide", "Search guides", "Clear search", "No matching guides", "Guide language", "Guide not found", "Back", "Forward", "Previous match", "Next match", "Copy code", "Copied", "Copy failed", "In this guide"),
    };

    public IReadOnlyList<HelpTreeNode> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Tree;
        var terms = SearchTerms(query);
        var phrase = string.Join(' ', terms);
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var documents = _content.Documents.Values.Select(doc => (Document: doc, Title: FoldWidth(doc.Title))).ToArray();
        var titles = documents
            .Where(item => terms.All(term => item.Title.Contains(term, comparison)))
            .OrderByDescending(item => item.Title.Equals(phrase, comparison))
            .ThenByDescending(item => item.Title.StartsWith(phrase, comparison))
            .ThenByDescending(item => item.Title.Contains(phrase, comparison))
            .Select(item => new HelpTreeNode(item.Document.Title, item.Document, [])).ToArray();
        if (titles.Length > 0) return titles;

        return documents
            .Where(item => terms.All(term => item.Title.Contains(term, comparison) ||
                item.Document.Blocks.Any(block => FoldWidth(block.Text).Contains(term, comparison))))
            .Select(item => new HelpTreeNode(item.Document.Title, item.Document, [])).ToArray();
    }

    internal static string[] SearchTerms(string? query) =>
        FoldWidth(query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // Fold only ASCII width variants for comparison. Guide text and copied commands stay intact.
    internal static string FoldWidth(string text)
    {
        var start = text.AsSpan().IndexOfAnyInRange('！', '～');
        if (start < 0) return text;
        var chars = text.ToCharArray();
        for (var i = start; i < chars.Length; i++)
            if (chars[i] is >= '！' and <= '～') chars[i] = (char)(chars[i] - 0xFEE0);
        return new string(chars);
    }

    public void SelectLanguage(string requestedLanguage) =>
        ChangeLanguage(_catalog.ResolveLanguage(requestedLanguage), null);

    private void ChangeLanguage(LocalizedHelpContent next, HelpDocument? destination)
    {
        if (ReferenceEquals(_content, next)) return;
        var previousRoute = _currentDocument?.Route;
        _content = next;
        _currentDocument = destination ?? (previousRoute is not null && _content.Routes.TryGetValue(previousRoute, out var translated)
            ? translated
            : _content.Documents.Values.FirstOrDefault());
        _status = string.Empty;
        ResetHistory();
        Notify(nameof(Labels));
        Notify(nameof(Tree));
        Notify(nameof(SelectedLanguage));
        Notify(nameof(CurrentDocument));
        Notify(nameof(Status));
    }

    private void ResetHistory()
    {
        _history.Clear();
        if (_currentDocument is not null) _history.Add(_currentDocument);
        _position = _history.Count - 1;
    }

    public bool CanGoBack => _position > 0;
    public bool CanGoForward => _position + 1 < _history.Count;

    public bool MoveInHistory(bool forward)
    {
        if (forward ? !CanGoForward : !CanGoBack) return false;
        _position += forward ? 1 : -1;
        Display(_history[_position]);
        return true;
    }

    public void Open(HelpDocument document)
    {
        if (_currentDocument != document)
        {
            _history.RemoveRange(_position + 1, _history.Count - _position - 1);
            _history.Add(document);
            if (_history.Count > 64) _history.RemoveAt(0);
            _position = _history.Count - 1;
        }
        Display(document);
    }

    private void Display(HelpDocument document)
    {
        _currentDocument = document;
        _status = string.Empty;
        Notify(nameof(CurrentDocument));
        Notify(nameof(Status));
    }

    public void Navigate(Uri uri)
    {
        var query = ParseQuery(uri.Query);
        var content = query.TryGetValue("lang", out var language) || query.TryGetValue("language", out language)
            ? _catalog.ResolveLanguage(language) : _content;
        var route = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
        content.Routes.TryGetValue(route, out var document);
        if (!ReferenceEquals(content, _content))
            ChangeLanguage(content, document);
        else if (document is not null)
            Open(document);
        if (document is not null) return;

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
    string Language, string Unavailable, string Back, string Forward, string PreviousMatch, string NextMatch,
    string CopyCode, string Copied, string CopyFailed, string Sections);
