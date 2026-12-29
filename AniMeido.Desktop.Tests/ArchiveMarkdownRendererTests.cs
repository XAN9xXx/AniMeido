using AniMeido.Plugin.Base.Views;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Xunit;

namespace AniMeido.Desktop.Tests;

[Collection(UnoHeadlessTestHost.CollectionName)]
public sealed class ArchiveMarkdownRendererTests
{
    [Fact]
    public Task NotesRenderHeadingsEntitiesAndImageLabelsAsLocalText()
        => WithPreview(preview =>
        {
            ArchiveMarkdownRenderer.Render(preview, """
                # 作品笔记

                正文 &amp; [网站](https://example.invalid) ![封面](https://example.invalid/image.png)

                <https://example.invalid/notes> 和 <b>原文</b>
                """);

            var paragraphs = Paragraphs(preview);
            Assert.Equal(["作品笔记", "正文 & 网站 [图片] 封面", "https://example.invalid/notes 和 <b>原文</b>"],
                paragraphs.Select(Text));
            Assert.Equal(25, paragraphs[0].FontSize);
            Assert.All(paragraphs.SelectMany(paragraph => paragraph.Inlines), inline => Assert.IsType<Run>(inline));
        });

    [Fact]
    public Task HeadingDepthAndNestedEmphasisSurviveLinkFlattening()
        => WithPreview(preview =>
        {
            ArchiveMarkdownRenderer.Render(preview, "## 分集\n\n#### 片尾\n\n[**重点和*斜体***](https://example.invalid)");

            var paragraphs = Paragraphs(preview);
            Assert.Equal(["分集", "片尾", "重点和斜体"], paragraphs.Select(Text));
            Assert.Equal(21, paragraphs[0].FontSize);
            Assert.Equal(18, paragraphs[1].FontSize);
            Assert.Equal(FontWeights.Bold, paragraphs[1].FontWeight);
            var bold = Assert.IsType<Span>(Assert.Single(paragraphs[2].Inlines));
            Assert.Equal(FontWeights.SemiBold, bold.FontWeight);
            var italic = Assert.IsType<Span>(bold.Inlines.Last());
            Assert.Equal(Windows.UI.Text.FontStyle.Italic, italic.FontStyle);
        });

    [Fact]
    public Task ListsKeepTheirStartNumberAndQuotesDoNotLeakIntoTheNextParagraph()
        => WithPreview(preview =>
        {
            ArchiveMarkdownRenderer.Render(preview, """
                3. 第三集
                4. 第四集

                - 片头
                - 片尾

                > 台词

                ---

                观后感
                """);

            Assert.Equal(["3. 第三集", "4. 第四集", "• 片头", "• 片尾", "│ 台词", "────────", "观后感"],
                Paragraphs(preview).Select(Text));
        });

    [Fact]
    public Task CodeKeepsMarkupLiteralAndInlineLineBreaksRemainVisible()
        => WithPreview(preview =>
        {
            ArchiveMarkdownRenderer.Render(preview, "今天看了 `*标题*`  \n下一集\n\n~~~\n**未解析**\n~~~");

            var paragraphs = Paragraphs(preview);
            Assert.Equal(["今天看了 *标题*\n下一集", "**未解析**"], paragraphs.Select(Text));
            var code = Assert.Single(paragraphs[0].Inlines.OfType<Run>(), run => run.Text == "*标题*");
            Assert.Equal("Consolas", code.FontFamily.Source);
            Assert.Equal("Consolas", paragraphs[1].FontFamily.Source);
            Assert.Equal(14, paragraphs[1].FontSize);
        });

    [Theory]
    [InlineData(null)]
    [InlineData(" \t\n")]
    public Task ClearingANoteReplacesThePreviousPreviewWithOnePlaceholder(string? blank)
        => WithPreview(preview =>
        {
            ArchiveMarkdownRenderer.Render(preview, "旧作品\n\n旧笔记");
            ArchiveMarkdownRenderer.Render(preview, blank);
            Assert.Equal("还没有作品笔记。", Text(Assert.Single(Paragraphs(preview))));
        });

    private static Task WithPreview(Action<RichTextBlock> check)
        => UnoHeadlessTestHost.RunAsync(_ =>
        {
            check(new RichTextBlock());
            return Task.CompletedTask;
        });

    private static Paragraph[] Paragraphs(RichTextBlock preview)
        => preview.Blocks.Select(block => Assert.IsType<Paragraph>(block)).ToArray();

    private static string Text(Paragraph paragraph) => string.Concat(paragraph.Inlines.Select(Text));

    private static string Text(Inline inline) => inline switch
    {
        Run run => run.Text,
        LineBreak => "\n",
        _ => string.Concat(Assert.IsType<Span>(inline).Inlines.Select(Text)),
    };
}
