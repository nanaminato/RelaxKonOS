using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace RelaxKonOS.App.Shared;

// Compiled into each application. The window owner supplies the live session/permission check.
internal static class UninstallDialogs
{
    internal static Control Confirm(string[] descriptions, Func<string, string> label, Func<bool> allowed,
        Action<bool> submit, Action cancel)
    {
        var rows = new StackPanel { Spacing = 12 };
        for (var i = 0; i < descriptions.Length; i++)
            rows.Children.Add(Text($"{i + 1}.  {descriptions[i]}"));
        var confirm = new Button { Classes = { "primary" }, Content = label("uninstall_issue") };
        confirm.Click += (_, _) => submit(allowed());
        return Frame(label("uninstall_warning"), rows, Cancel(label, cancel), confirm);
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static Button Cancel(Func<string, string> label, Action cancel)
    {
        var button = new Button { Content = label("cancel") };
        button.Click += (_, _) => cancel();
        return button;
    }

    private static Grid Frame(string hint, Control content, params Control[] actions)
    {
        var scroll = new ScrollViewer { Content = content };
        Grid.SetRow(scroll, 1);
        var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 4 };
        foreach (var control in actions) bar.Children.Add(control);
        Grid.SetRow(bar, 2);
        return new Grid { Margin = new Thickness(20), RowSpacing = 16,
            RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { Text(hint), scroll, bar } };
    }

    internal static Control Picker<T>(T[] items, Func<T, string> describe, Func<string, string> label, Func<bool> allowed,
        Action<T[]> submit, Action cancel)
    {
        var review = new Button { Classes = { "primary" }, IsEnabled = false };
        var rows = new StackPanel { Spacing = 8 };
        var chosen = new List<T>();
        var labels = new List<TextBlock>();
        var descriptions = items.Select(describe).ToArray();
        void Update()
        {
            for (var i = 0; i < labels.Count; i++)
            {
                var position = chosen.IndexOf(items[i]);
                labels[i].Text = position < 0 ? descriptions[i] : $"{position + 1}.  {descriptions[i]}";
            }
            review.Content = string.Format(label("uninstall_review"), chosen.Count);
            review.IsEnabled = chosen.Count is > 0 and <= 16;
        }
        foreach (var item in items)
        {
            var caption = Text(descriptions[labels.Count]);
            labels.Add(caption);
            var box = new CheckBox { Content = caption, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            box.IsCheckedChanged += (_, _) =>
            {
                if (box.IsChecked == true) chosen.Add(item);
                else chosen.Remove(item);
                Update();
            };
            rows.Children.Add(box);
        }
        Update();
        review.Click += (_, _) =>
        {
            if (allowed() && chosen.Count is > 0 and <= 16) submit(chosen.ToArray());
            else cancel();
        };
        return Frame(label("uninstall_pick"), rows, Cancel(label, cancel), review);
    }

    internal static Control Codes(DateTimeOffset expires, string options, IEnumerable<string> descriptions,
        Func<string> codes, Func<string, string> label, Func<bool> allowed, Action close)
    {
        var reveal = new CheckBox { Content = label("uninstall_reveal") };
        var code = new SelectableTextBlock { Text = "", TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var rows = new StackPanel { Spacing = 10 };
        rows.Children.Add(Text(options));
        rows.Children.Add(reveal);
        rows.Children.Add(code);
        foreach (var description in descriptions) rows.Children.Add(Text(description));
        var revoke = new Button { Content = label("uninstall_revoke"), Classes = { "primary" } };
        var view = Frame(string.Format(label("uninstall_instructions"), expires.ToLocalTime().ToString("T")), rows, revoke);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        var closed = false;
        bool Valid() => !closed && allowed() && expires > DateTimeOffset.UtcNow;
        void Clear()
        {
            closed = true;
            timer.Stop();
            reveal.IsChecked = false;
            code.Text = "";
        }
        void Finish()
        {
            if (closed) return;
            Clear();
            close();
        }
        reveal.IsCheckedChanged += (_, _) =>
        {
            code.IsVisible = reveal.IsChecked == true && Valid();
            code.Text = code.IsVisible ? codes() : "";
        };
        revoke.Click += (_, _) => Finish();
        timer.Tick += (_, _) => { if (!Valid()) Finish(); };
        view.AttachedToVisualTree += (_, _) => timer.Start();
        view.DetachedFromVisualTree += (_, _) => Clear();
        return view;
    }
}
