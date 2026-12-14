namespace RelaxKonOS.Examples.HelpCenter.Services;

internal enum GuideBlockKind { Paragraph, Heading, ListItem, Code, Rule }

internal sealed record GuideBlock(GuideBlockKind Kind, string Text, string Marker = "", int Level = 0)
{
    internal static IReadOnlyList<GuideBlock> Parse(string markdown)
    {
        var blocks = new List<GuideBlock>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        var codeLines = new List<string>();
        var inCode = false;

        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            blocks.Add(new(GuideBlockKind.Paragraph, string.Join(" ", paragraph)));
            paragraph.Clear();
        }

        void FlushCode()
        {
            if (codeLines.Count == 0) return;
            blocks.Add(new(GuideBlockKind.Code, string.Join(Environment.NewLine, codeLines)));
            codeLines.Clear();
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                if (inCode) FlushCode();
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                codeLines.Add(rawLine);
                continue;
            }
            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                continue;
            }
            if (line is "---" or "***")
            {
                FlushParagraph();
                blocks.Add(new(GuideBlockKind.Rule, string.Empty));
                continue;
            }
            var heading = line.TakeWhile(character => character == '#').Count();
            if (heading > 0 && line.Length > heading && line[heading] == ' ')
            {
                FlushParagraph();
                blocks.Add(new(GuideBlockKind.Heading, line[(heading + 1)..], Level: heading));
                continue;
            }
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(new(GuideBlockKind.ListItem, line[2..], "•"));
                continue;
            }
            var number = line.IndexOf(". ", StringComparison.Ordinal);
            if (number > 0 && line[..number].All(char.IsDigit))
            {
                FlushParagraph();
                blocks.Add(new(GuideBlockKind.ListItem, line[(number + 2)..], line[..(number + 1)]));
                continue;
            }
            paragraph.Add(line.Trim());
        }
        FlushParagraph();
        if (inCode) FlushCode();
        return blocks;
    }
}
