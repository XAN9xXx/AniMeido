using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace AniMeido.Plugin.Base.Views;

// 笔记只生成原生文本。链接与图片保留可读文字，不导航、不加载外部资源。
internal static class ArchiveMarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().DisableHtml().Build();

    public static void Render(RichTextBlock target, string? source)
    {
        target.Blocks.Clear();
        if (string.IsNullOrWhiteSpace(source))
        {
            target.Blocks.Add(PlainText("还没有作品笔记。"));
            return;
        }

        foreach (var block in Markdown.Parse(source, Pipeline))
            AddBlock(target, block);
    }

    private static Paragraph PlainText(string text) => new() { Inlines = { new Run { Text = text } } };

    private static void AddBlock(RichTextBlock target, Markdig.Syntax.Block block, string prefix = "")
    {
        switch (block)
        {
            case ListBlock list:
                var index = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                foreach (var item in list)
                    AddBlock(target, item, list.IsOrdered ? $"{index++}. " : "• ");
                break;
            case QuoteBlock quote:
                foreach (var child in quote)
                    AddBlock(target, child, "│ ");
                break;
            case ThematicBreakBlock:
                target.Blocks.Add(PlainText("────────"));
                break;
            case ContainerBlock group:
                foreach (var child in group)
                    AddBlock(target, child, prefix);
                break;
            case LeafBlock leaf:
                target.Blocks.Add(CreateParagraph(leaf, prefix));
                break;
        }
    }

    private static Paragraph CreateParagraph(LeafBlock leaf, string prefix)
    {
        var paragraph = new Paragraph
        {
            Margin = new Microsoft.UI.Xaml.Thickness(0, 0, 0, 10),
        };
        if (prefix.Length > 0)
        {
            paragraph.Inlines.Add(new Run { Text = prefix });
        }

        if (leaf is HeadingBlock heading)
        {
            paragraph.FontSize = heading.Level switch
            {
                1 => 25,
                2 => 21,
                _ => 18,
            };
            paragraph.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
            paragraph.Margin = new Microsoft.UI.Xaml.Thickness(0, 14, 0, 10);
        }

        if (leaf is CodeBlock)
        {
            paragraph.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas");
            paragraph.FontSize = 14;
            paragraph.Margin = new Microsoft.UI.Xaml.Thickness(0, 8, 0, 14);
            paragraph.Inlines.Add(new Run { Text = leaf.Lines.ToString() });
        }
        else if (leaf.Inline is { } inline)
        {
            AddInline(paragraph.Inlines, inline);
        }
        else if (leaf.Lines.Count > 0)
        {
            paragraph.Inlines.Add(new Run { Text = leaf.Lines.ToString() });
        }

        return paragraph;
    }

    private static void AddInline(InlineCollection output, ContainerInline parent)
    {
        foreach (var child in parent)
        {
            switch (child)
            {
                case LiteralInline literal:
                    output.Add(new Run { Text = literal.Content.ToString() });
                    break;
                case CodeInline code:
                    output.Add(new Run
                    {
                        Text = code.Content,
                        FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                    });
                    break;
                case LineBreakInline:
                    output.Add(new LineBreak());
                    break;
                case HtmlEntityInline entity:
                    // “&amp;”这类实体按解码后的字符显示，不能丢掉。
                    output.Add(new Run { Text = entity.Transcoded.ToString() });
                    break;
                case AutolinkInline autolink:
                    // <https://…> 只显示链接文字，不可点击。
                    output.Add(new Run { Text = autolink.Url });
                    break;
                case EmphasisInline emphasis:
                    var span = new Span();
                    if (emphasis.DelimiterCount >= 2)
                    {
                        span.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    }
                    else
                    {
                        span.FontStyle = Windows.UI.Text.FontStyle.Italic;
                    }
                    AddInline(span.Inlines, emphasis);
                    output.Add(span);
                    break;
                case LinkInline link:
                    if (link.IsImage)
                    {
                        output.Add(new Run { Text = "[图片] " });
                    }
                    AddInline(output, link);
                    break;
                case ContainerInline nested:
                    AddInline(output, nested);
                    break;
            }
        }
    }
}
