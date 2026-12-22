//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Controls.Messages.Content;
using Telegram.Controls.Messages.Service;
using Telegram.Converters;
using Telegram.Native;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.Foundation;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace Telegram.Common
{
    /// <summary>
    /// The host-specific parts of rendering a page: everything a PageBlock needs
    /// that differs between a rich message in a bubble and a full instant view.
    /// </summary>
    public interface IPageBlockContext
    {
        IClientService ClientService { get; }

        /// <summary>Whether new text blocks start with a skeleton, while the host waits on a translation.</summary>
        bool IsSkeletonVisible { get; }

        /// <summary>
        /// Media blocks reuse the message content controls, so each needs a message to sit in.
        /// </summary>
        MessageViewModel CreateMessage(long id, MessageContent content);

        /// <summary>A link or entity was tapped. In-page anchors are handled before this is called.</summary>
        void TextEntityClick(TextEntityClickEventArgs args);

        /// <summary>
        /// A plain url was activated by something that isn't a text entity — a related
        /// article, for instance. A page opens it as an instant view when it can; a
        /// message hands it to the usual link handling.
        /// </summary>
        void OpenUrl(string url);

        /// <summary>
        /// A pageBlockButtonRow / richTextButton was tapped. A rich message can answer
        /// every button type (it has a chat and a message id); an instant view can't.
        /// </summary>
        void OpenInlineButton(InlineButton button);
    }

    /// <summary>
    /// Turns a PageBlock tree into XAML, with no opinion about how the result is
    /// hosted: <see cref="InstantContent"/> stacks the elements in a panel, while
    /// InstantPage puts each top-level block in a virtualizing list. Everything that
    /// depends on the host goes through <see cref="IPageBlockContext"/>.
    ///
    /// This is the single implementation of the block -> element mapping. Adding a
    /// PageBlock type means touching it once.
    /// </summary>
    public partial class PageBlockRenderer
    {
        private readonly IPageBlockContext _context;

        // Anchor blocks register here so in-page links can scroll to them.
        private readonly Dictionary<string, Border> _anchors = new();

        public double HorizontalPadding { get; set; } = 12;

        /// <summary>
        /// The gap between two paragraphs. None in a message, where each typed line is one; a web
        /// page has nothing else to tell its own apart.
        /// </summary>
        public double ParagraphSpacing { get; set; }

        public PageBlockRenderer(IPageBlockContext context)
        {
            _context = context;
        }

        /// <summary>
        /// Finds a registered anchor, for hosts that scroll to one themselves (a page
        /// opened at a #fragment). In-page anchor links are handled internally.
        /// </summary>
        public bool TryGetAnchor(string name, out Border anchor)
        {
            return _anchors.TryGetValue(name, out anchor);
        }

        /// <summary>
        /// Releases the text blocks and the anchors under an element the host is dropping. A
        /// DirectTextBlock owns a native layout and the surface it drew into, and nothing else here
        /// gives them back: these blocks belong to no pool and are never recycled, so without this
        /// they wait for the GC to collect the wrapper.
        ///
        /// Per removed element rather than wholesale, because a host that diffs its tree keeps the
        /// blocks it did not remove, and clearing one still in use blanks it.
        /// </summary>
        public void Release(UIElement root)
        {
            Visit(root, VisitAction.Release);
        }

        /// <summary>
        /// Shows or hides the skeleton of the texts already built under an element. The ones built
        /// later take <see cref="IPageBlockContext.IsSkeletonVisible"/>.
        /// </summary>
        public void ShowHideSkeleton(UIElement root, bool show)
        {
            Visit(root, show ? VisitAction.ShowSkeleton : VisitAction.HideSkeleton);
        }

        private enum VisitAction
        {
            Release,
            ShowSkeleton,
            HideSkeleton
        }

        // Down the content rather than the visual tree: a quote whose template is not applied yet,
        // a closed details and a slide not shown yet have their texts in the first alone.
        private void Visit(object element, VisitAction action)
        {
            switch (element)
            {
                case DirectTextBlock direct:
                    if (action == VisitAction.Release)
                    {
                        direct.TextEntityClick -= Block_TextEntityClick;
                        direct.Clear();
                    }
                    else
                    {
                        direct.ShowHideSkeleton(action == VisitAction.ShowSkeleton);
                    }
                    break;
                case FormattedTextBlock block:
                    if (action == VisitAction.Release)
                    {
                        block.TextEntityClick -= Block_TextEntityClick;
                    }

                    block.ShowHideSkeleton(action == VisitAction.ShowSkeleton);
                    break;
                case ReplyMarkupInlineButton button:
                    // A label is built without a skeleton, so it never gets one later either.
                    if (action == VisitAction.Release)
                    {
                        Visit(button.Content, action);
                    }
                    break;
                case DetailsBlock details:
                    Visit(details.Header, action);
                    Visit(details.Content, action);
                    break;
                case FlipView flip:
                    foreach (var item in flip.Items)
                    {
                        Visit(item, action);
                    }
                    break;
                case Panel panel:
                    foreach (var child in panel.Children)
                    {
                        Visit(child, action);
                    }
                    break;
                case Border border:
                    if (action == VisitAction.Release && border.Tag is PageBlockAnchor anchor && _anchors.TryGetValue(anchor.Name, out var current) && current == border)
                    {
                        _anchors.Remove(anchor.Name);
                    }

                    Visit(border.Child, action);
                    break;
                case ContentControl control:
                    Visit(control.Content, action);
                    break;
            }
        }

        public FrameworkElement ProcessBlock(PageBlock block, PageBlock parent = null)
        {
            return block switch
            {
                // IV only
                PageBlockCover cover => ProcessCover(cover),
                PageBlockAuthorDate authorDate => ProcessAuthorDate(authorDate),
                PageBlockEmbeddedPost embedPost => ProcessEmbedPost(embedPost),
                PageBlockEmbedded embed => ProcessEmbed(embed),
                PageBlockRelatedArticles relatedArticles => ProcessRelatedArticles(relatedArticles),
                PageBlockHeader or PageBlockSubheader or PageBlockTitle or PageBlockSubtitle or PageBlockKicker => ProcessText(block, false, true),
                // Rich messages only
                PageBlockThinking thinking => ProcessThinking(thinking),
                // All
                PageBlockFooter or PageBlockParagraph or PageBlockSectionHeading => ProcessText(block, false, true),
                PageBlockBlockQuote blockquote => ProcessBlockquote(blockquote, blockquote.Blocks),
                PageBlockDivider divider => ProcessDivider(divider),
                PageBlockPhoto photo => ProcessPhoto(photo, parent),
                PageBlockList list => ProcessList(list),
                PageBlockVideo video => ProcessVideo(video, parent),
                PageBlockAnimation animation => ProcessAnimation(animation),
                PageBlockSlideshow slideshow => ProcessSlideshow(slideshow),
                PageBlockCollage collage => ProcessCollage(collage),
                PageBlockPullQuote pullquote => ProcessPullquote(pullquote),
                PageBlockExpandableBlockQuote expandable => ProcessBlockquote(expandable, expandable.Blocks, true),
                PageBlockDocument document => ProcessDocument(document),
                PageBlockButtonRow buttonRow => ProcessButtonRow(buttonRow),
                PageBlockAnchor anchor => ProcessAnchor(anchor),
                PageBlockPreformatted preformatted => ProcessPreformatted(preformatted),
                // TODO: not drawn yet, so it takes no room rather than claiming the build is too old.
                PageBlockChatLink => new Border(),
                PageBlockDetails details => ProcessDetails(details),
                PageBlockTable table => ProcessTable(table),
                PageBlockMap map => ProcessMap(map),
                PageBlockAudio audio => ProcessAudio(audio),
                PageBlockVoiceNote voiceNote => ProcessVoiceNote(voiceNote),
                PageBlockMathematicalExpression math => ProcessMath(math),
                // pageBlockUnsupported, or a block this renderer doesn't handle: either way
                // the build is too old to show it.
                _ => ProcessUnsupported(),
            };
        }

        #region 3.0

        private FrameworkElement ProcessThinking(PageBlockThinking thinking)
        {
            // TODO: animation
            return ProcessText(thinking, false, true);
        }

        private FrameworkElement ProcessMath(PageBlockMathematicalExpression math)
        {
            var tex = new RichMathImage
            {
                Source = math.Expression,
                QuoteSource = math
            };

            if (tex.IsValid)
            {
                // TODO: Max width
                if (tex.PixelWidth > 432)
                {
                    return new ScrollViewer
                    {
                        Content = tex,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollMode = ScrollMode.Auto,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        VerticalScrollMode = ScrollMode.Disabled
                    };
                }

                return tex;
            }

            var text = ProcessText(new PageBlockParagraph(new RichTextPlain(math.Expression)), false, true);
            SetQuoteSource(text, math);

            return text;
        }

        #endregion

        #region 2.0

        private FrameworkElement ProcessMap(PageBlockMap map)
        {
            var message = _context.CreateMessage(0, new MessageLocation(map.Location));

            var content = new LocationContent(message);
            SetMediaLayout(content, HorizontalAlignment.Center);

            return WithCaption(content, map.Caption, 12);
        }

        private FrameworkElement ProcessRelatedArticles(PageBlockRelatedArticles relatedArticles)
        {
            var panel = new StackPanel();

            var header = ProcessText(relatedArticles, false, false);
            if (header != null)
            {
                var border = new Border { Style = GetStyle("BlockRelatedArticlesHeaderPanelStyle") };
                border.Child = header;

                panel.Children.Add(border);
            }

            foreach (var article in relatedArticles.Articles)
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(1, GridUnitType.Star);
                grid.ColumnDefinitions.Add(1, GridUnitType.Auto);
                grid.RowDefinitions.Add(1, GridUnitType.Auto);
                grid.RowDefinitions.Add(1, GridUnitType.Auto);

                var title = new TextBlock { Text = article.Title };
                var description = new TextBlock { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, Style = GetStyle("BlockAuthorDateTextBlockStyle") };

                if (string.IsNullOrEmpty(article.Author))
                {
                    description.Text = article.Description;
                }
                else
                {
                    description.Text = article.Author;

                    if (article.PublishDate > 0)
                    {
                        description.Text += " — " + Formatter.Date(article.PublishDate, Strings.chatFullDate);
                    }
                }

                if (article.Photo != null)
                {
                    var photo = new ImageView
                    {
                        Width = 36,
                        Height = 36,
                        Stretch = Stretch.UniformToFill,
                        VerticalAlignment = VerticalAlignment.Top
                    };

                    var file = article.Photo.GetSmall()?.Photo;
                    if (file != null)
                    {
                        photo.SetSource(_context.ClientService, file, 36, 36);
                    }

                    Grid.SetColumn(photo, 1);
                    Grid.SetRowSpan(photo, 2);

                    grid.Children.Add(photo);
                }

                Grid.SetRow(description, 1);

                grid.Children.Add(title);
                grid.Children.Add(description);

                var button = new SettingsButton { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Margin = new Thickness(-12, 0, -12, 0) };
                button.Content = grid;

                // Named handler with the url on the Tag, not a lambda closing over the
                // article: one handler instance for the whole list, and it can be removed.
                button.Tag = article.Url;
                button.Click += RelatedArticle_Click;

                panel.Children.Add(button);
            }

            return panel;
        }

        private void RelatedArticle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string url })
            {
                _context.OpenUrl(url);
            }
        }

        // The span is untrusted and every unit of it becomes a ColumnDefinition and a slot in the
        // occupancy array, so it is capped where HTML caps it.
        private static int ClampColspan(int colspan) => Math.Clamp(colspan, 1, 1000);

        private FrameworkElement ProcessTable(PageBlockTable table)
        {
            // A table can arrive with no rows at all, and Max has nothing to reduce over. There is
            // no grid to build either, so render just the caption.
            if (table.Cells.Count == 0)
            {
                return ProcessText(table, true, false);
            }

            var grid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(HorizontalPadding, 0, HorizontalPadding, 0)
            };

            var thickness = table.IsBordered ? 1 : 0;
            var padding = table.IsCompact
                ? new Thickness(4, 2, 4, 2)
                : new Thickness(8, 4, 8, 4);

            var columns = 0;
            foreach (var line in table.Cells)
            {
                var width = 0;
                foreach (var cell in line)
                {
                    width += ClampColspan(cell.Colspan);
                }

                columns = Math.Max(columns, width);
            }

            var rows = table.Cells.Count;

            for (int i = 0; i < columns; i++)
            {
                // A placeholder: TableRoot resolves the real widths, in pixels, once it knows
                // how much room the table has. Nothing under the ScrollViewer can, as it
                // measures the grid with an infinite width.
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            }

            for (int i = 0; i < rows; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            // Tracks slots already covered by a colspan/rowspan from a previously placed cell,
            // so later cells (including ones receiving a rowspan from a row above) flow around them.
            var occupied = new bool[rows, columns];

            var headerStyle = GetStyle("BlockTableHeaderStyle");
            var cellStyle = GetStyle("BlockTableCellStyle");

            // Where each cell ended up, for TableRoot to measure the columns from. Collected
            // here rather than walked again, as the placement below is the answer.
            var placed = new List<TableRoot.Cell>(table.Cells.Count);

            var row = 0;
            foreach (var line in table.Cells)
            {
                var column = 0;

                foreach (var cell in line)
                {
                    // Skip past any slots already taken by spans.
                    while (column < columns && occupied[row, column])
                    {
                        column++;
                    }

                    // Defend against malformed input that declares more cells than columns.
                    if (column >= columns)
                    {
                        break;
                    }

                    var colspan = Math.Min(ClampColspan(cell.Colspan), columns - column);
                    var rowspan = Math.Min(Math.Max(1, cell.Rowspan), rows - row);

                    var lastColumn = column + colspan - 1;
                    var lastRow = row + rowspan - 1;

                    placed.Add(new TableRoot.Cell(cell.Text, column, colspan));

                    // Wrapping is what both engines do unasked, so only the alignment is set
                    // here - the cell says which, and a table is the one place a page does.
                    var textBlock = CreateTextBlock(false);
                    textBlock.TextAlignment = cell.Align switch
                    {
                        PageBlockHorizontalAlignmentCenter => TextAlignment.Center,
                        PageBlockHorizontalAlignmentRight => TextAlignment.Right,
                        _ => TextAlignment.Left
                    };

                    var cellElement = textBlock as FrameworkElement;
                    cellElement.VerticalAlignment = cell.Valign switch
                    {
                        PageBlockVerticalAlignmentMiddle => VerticalAlignment.Center,
                        PageBlockVerticalAlignmentBottom => VerticalAlignment.Bottom,
                        _ => VerticalAlignment.Top
                    };

                    if (cell.Text != null)
                    {
                        textBlock.SetText(_context.ClientService, cell.Text);
                        SetQuoteSource(textBlock, cell.Text);
                    }

                    var border = new Border
                    {
                        Style = cell.IsHeader || (table.IsStriped && row % 2 == 0) ? headerStyle : cellStyle,
                        // Collapsed borders: left only on the first column, top only on the first
                        // row; right/bottom always drawn so adjacent edges don't double up.
                        BorderThickness = new Thickness(
                            column == 0 ? thickness : 0,
                            row == 0 ? thickness : 0,
                            thickness,
                            thickness),
                        // Round only the outer corners, measured against the cell's trailing edge
                        // so spanned cells still round correctly.
                        CornerRadius = new CornerRadius(
                            column == 0 && row == 0 ? 4 : 0,
                            lastColumn == columns - 1 && row == 0 ? 4 : 0,
                            lastColumn == columns - 1 && lastRow == rows - 1 ? 4 : 0,
                            column == 0 && lastRow == rows - 1 ? 4 : 0),
                        Padding = padding,
                        Child = cellElement
                    };

                    Grid.SetRow(border, row);
                    Grid.SetRowSpan(border, rowspan);
                    Grid.SetColumn(border, column);
                    Grid.SetColumnSpan(border, colspan);

                    grid.Children.Add(border);

                    // Mark every covered slot.
                    for (int r = row; r <= lastRow; r++)
                    {
                        for (int c = column; c <= lastColumn; c++)
                        {
                            occupied[r, c] = true;
                        }
                    }

                    column += colspan;
                }

                row++;
            }

            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Disabled,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = grid
            };

            var root = new TableRoot(scroll, grid, placed, columns, padding, thickness);

            var caption = ProcessText(table, true, false);
            if (caption != null)
            {
                var panel = new StackPanel();
                panel.Children.Add(caption);
                panel.Children.Add(root);
                return panel;
            }

            return root;
        }

        // A table takes the width its content needs: the columns get their natural widths when
        // they fit, and the rest of the bubble when it is wider for something else, share out
        // what there is when they do not, and the ScrollViewer comes into play once the columns
        // cannot be squeezed to fit without wrapping their text narrower than a reader can
        // follow. Nothing under the ScrollViewer can decide this, as it measures the grid with an
        // infinite width, so the panel that sees the real constraint resolves the columns and
        // hands them to the grid.
        private sealed partial class TableRoot : Panel
        {
            public readonly struct Cell
            {
                public Cell(RichText text, int column, int colspan)
                {
                    Text = text;
                    Column = column;
                    Colspan = colspan;
                }

                public readonly RichText Text;
                public readonly int Column;
                public readonly int Colspan;
            }

            // Wide enough that nothing wraps, so the widest line is the natural width.
            private const double Unconstrained = 100000;

            // A whole layout pixel a column gets over what the text measured. The cell is laid
            // out by RichTextBlock and measured here by DirectWrite, and the packaged font the
            // two are pointed at carries no Latin glyphs, so each resolves the fallback that
            // actually draws the text on its own and their line widths part company in the last
            // fraction. A pixel of room per column is cheaper than a line that wraps for it.
            private const double Slop = 1;

            private readonly ScrollViewer _scroll;
            private readonly Grid _grid;
            private readonly List<Cell> _cells;
            private readonly int _columns;
            private readonly Thickness _padding;
            private readonly double _thickness;
            private readonly TableColumns _resolver = new TableColumns(Slop, 0);

            private bool _measured;
            private double _fontSize;
            private double _scale = 1;

            public TableRoot(ScrollViewer scroll, Grid grid, List<Cell> cells, int columns, Thickness padding, double thickness)
            {
                _scroll = scroll;
                _grid = grid;
                _cells = cells;
                _columns = columns;
                _padding = padding;
                _thickness = thickness;

                Children.Add(scroll);
            }

            protected override Size MeasureOverride(Size availableSize)
            {
                EnsureMetrics(AppSettings.Appearance.MessageFontSize * BootStrapper.Current.TextScaleFactor, XamlRoot?.RasterizationScale ?? 1);

                // The grid's margin is inside the ScrollViewer, so that a scrolled table's borders
                // are not cut at the viewport's edge: the columns share what is left of the room.
                var margin = _resolver.Snap(_grid.Margin.Left) + _resolver.Snap(_grid.Margin.Right);
                var total = _resolver.Resolve(Math.Max(0, availableSize.Width - margin), false) + margin;

                _resolver.Apply(_grid, _scroll);

                var width = Math.Min(total, availableSize.Width);
                _scroll.Measure(new Size((float)width, availableSize.Height));

                // The width of the table, not of the ScrollViewer: that one reports whatever it
                // was offered, which is how a two word table used to fill a whole bubble.
                return new Size((float)width, _scroll.DesiredSize.Height);
            }

            // Measured, a table asks only for its content's width, so one alone does not widen its
            // bubble; arranged wider, beside a longer line, the grid's star columns fill the room.
            protected override Size ArrangeOverride(Size finalSize)
            {
                Children[0].Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
                return finalSize;
            }

            // The narrowest and widest each cell can be, measured once from the text itself.
            // Neither depends on how much room the table has, so the answer survives a resize;
            // the font size is the one input that can change under it.
            private void EnsureMetrics(double fontSize, double scale)
            {
                if (_measured && _fontSize == fontSize && _scale == scale)
                {
                    return;
                }

                _measured = true;
                _fontSize = fontSize;
                _scale = scale;

                _resolver.Begin(_columns, scale, _padding, _thickness);

                foreach (var cell in _cells)
                {
                    Measure(cell.Text, fontSize, out var min, out var max);
                    _resolver.Add(cell.Column, cell.Colspan, min, max);
                }

                _resolver.End();
            }

            // Both numbers off one DirectWrite layout per paragraph: the narrowest the text can
            // be laid out without breaking a word, and the widest line when nothing wraps it.
            private static void Measure(RichText text, double fontSize, out double min, out double max)
            {
                min = 0;
                max = 0;

                if (text == null)
                {
                    return;
                }

                var styled = TextStyleRun.GetText(text);

                for (int i = 0; i < styled.Paragraphs.Count; i++)
                {
                    var paragraph = styled.Paragraphs[i];
                    var entities = paragraph.GetParts(out var partial);

                    if (string.IsNullOrEmpty(partial))
                    {
                        continue;
                    }

                    var format = Direct2D.Current.CreateTextFormat2(partial, entities, fontSize, Unconstrained);
                    var widths = format.ContentWidths(fontSize, Unconstrained, paragraph.Direction == TextDirectionality.RightToLeft);

                    min = Math.Max(min, widths.X);
                    max = Math.Max(max, widths.Y);
                }
            }
        }

        private FrameworkElement ProcessDetails(PageBlockDetails details)
        {
            var inner = new StackPanel();
            AppendBlocks(inner, details.Blocks, details);

            return new DetailsBlock
            {
                Header = ProcessText(details, false, false),
                HeaderText = details.Header,
                IsOpen = details.IsOpen,
                Content = inner
            };
        }

        #endregion

        private FrameworkElement ProcessCover(PageBlockCover block)
        {
            return ProcessBlock(block.Cover, block);
        }

        private FrameworkElement ProcessAuthorDate(PageBlockAuthorDate block)
        {
            var parts = new MutableVector<RichText>();

            if (!block.Author.IsNullOrEmpty())
            {
                // Splice the author RichText into the "{0}" placeholder so the surrounding
                // text (e.g. "by {0}") stays correct regardless of where the locale puts it.
                var format = Strings.ArticleByAuthor;
                var placeholder = format.IndexOf("{0}", StringComparison.Ordinal);

                if (placeholder >= 0)
                {
                    var prefix = format.Substring(0, placeholder);
                    var suffix = format.Substring(placeholder + 3);

                    if (prefix.Length > 0)
                    {
                        parts.Add(new RichTextPlain(prefix));
                    }

                    parts.Add(block.Author);

                    if (suffix.Length > 0)
                    {
                        parts.Add(new RichTextPlain(suffix));
                    }
                }
                else
                {
                    parts.Add(block.Author);
                }
            }

            if (block.PublishDate > 0)
            {
                if (parts.Count > 0)
                {
                    parts.Add(new RichTextPlain(" — "));
                }

                parts.Add(new RichTextPlain(Formatter.Date(block.PublishDate, Strings.chatFullDate)));
            }

            if (parts.Count == 0)
            {
                return null;
            }

            var textBlock = CreateTextBlock(false);
            var element = textBlock as FrameworkElement;

            SetAutoFontSize(textBlock, false);
            ApplyStyle(element, InfoCaptionStyle, InfoCaptionDirectStyle);

            textBlock.SetText(_context.ClientService, new RichTexts(parts));

            return element;
        }

        private FrameworkElement ProcessText(PageBlock block, bool caption, bool adjustLineEnding)
        {
            var text = GetText(block, caption);
            if (PageBlockHelper.IsEmpty(text))
            {
                return null;
            }

            var textBlock = CreateTextBlock(adjustLineEnding);

            SetAutoFontSize(textBlock, false);
            ApplyTextStyle(textBlock, block, caption);

            // After the style: the paragraphs take the alignment there is when the text arrives.
            textBlock.SetText(_context.ClientService, text);
            SetQuoteSource(textBlock, text);

            return textBlock as FrameworkElement;
        }

        private static void SetQuoteSource(object element, object source)
        {
            if (element is ISelectableControl selectable)
            {
                selectable.QuoteSource = source;
            }
        }

        // The RichText a block renders as a styled text block. Returns null for blocks
        // that don't carry one (so ProcessText returns null for them).
        private static RichText GetText(PageBlock block, bool caption)
        {
            return block switch
            {
                PageBlockTitle title => title.Title,
                PageBlockSubtitle subtitle => subtitle.Subtitle,
                PageBlockHeader header => header.Header,
                PageBlockSubheader subheader => subheader.Subheader,
                PageBlockFooter footer => footer.Footer,
                PageBlockParagraph paragraph => paragraph.Text,
                PageBlockPreformatted preformatted => preformatted.Text,
                PageBlockBlockQuote blockquote => blockquote.Credit,
                PageBlockExpandableBlockQuote expandable => expandable.Credit,
                PageBlockPullQuote pullquote => caption ? pullquote.Credit : pullquote.Text,
                PageBlockDetails details => details.Header,
                PageBlockTable table => table.Caption,
                PageBlockRelatedArticles relatedArticles => relatedArticles.Header,
                PageBlockKicker kicker => kicker.Kicker,
                PageBlockSectionHeading heading => heading.Text,
                PageBlockThinking thinking => thinking.Text,
                _ => null
            };
        }

        // Applies the per-block-type appearance to the text block produced from GetText.
        private void ApplyTextStyle(ITextPresenter textBlock, PageBlock block, bool caption)
        {
            var element = textBlock as FrameworkElement;

            switch (block)
            {
                case PageBlockTitle:
                    textBlock.FontSize = 28;
                    textBlock.FontFamily = Theme.SerifFontFamily;
                    break;
                case PageBlockSubtitle:
                    textBlock.FontSize = 17;
                    break;
                case PageBlockHeader:
                    textBlock.FontSize = 24;
                    textBlock.FontFamily = Theme.SerifFontFamily;
                    break;
                case PageBlockSubheader:
                    textBlock.FontSize = 20;
                    textBlock.FontFamily = Theme.SerifFontFamily;
                    break;
                case PageBlockFooter:
                    ApplyStyle(element, InfoCaptionStyle, InfoCaptionDirectStyle);
                    break;
                case PageBlockBlockQuote:
                case PageBlockExpandableBlockQuote:
                    ApplyStyle(element, PullquoteCreditStyle, PullquoteCreditDirectStyle);
                    textBlock.FontWeight = FontWeights.SemiBold;
                    element.Margin = new Thickness(0, 0, 0, 0);
                    break;
                case PageBlockPullQuote:
                    textBlock.TextAlignment = TextAlignment.Center;
                    if (caption)
                    {
                        textBlock.FontWeight = FontWeights.SemiBold;
                    }
                    else
                    {
                        textBlock.FontStyle = FontStyle.Italic;
                    }
                    break;
                case PageBlockDetails:
                    textBlock.IsTextSelectionEnabled = false;
                    break;
                case PageBlockTable:
                    textBlock.TextAlignment = TextAlignment.Center;
                    element.Margin = new Thickness(0, 0, 0, 4);
                    break;
                case PageBlockSectionHeading heading:
                    textBlock.FontSize = 24 - ((heading.Size - 1) * 2);
                    textBlock.FontFamily = Theme.SerifFontFamily;
                    textBlock.FontWeight = FontWeights.SemiBold;
                    break;
                case PageBlockPreformatted:
                    textBlock.FontFamily = Theme.MonospaceFontFamily;
                    break;
            }
        }

        // Text selection across blocks is handled by _selectionManager (see
        // TextSelectionManager): each FormattedTextBlock implements ISelectableControl,
        // and the manager attaches to LayoutRoot. No per-block wiring is needed here.
        // Read once per process, like everywhere else this engine is picked: a page never
        // mixes the two.
        private static readonly bool _directText = AppSettings.Diagnostics.DirectTextDebug;

        /// <summary>
        /// Which engine this process builds page blocks with, for the diagnostics page: the flag
        /// is read once, so it cannot be answered by reading the setting back.
        /// </summary>
        public static bool IsDirectText => _directText;

        // Every text in a page, on whichever engine is in use. What the two disagree about is
        // how they are dressed - a Style targets a type - so ApplyStyle picks between the two
        // sets, and everything else here is ITextPresenter.
        private ITextPresenter CreateTextBlock(bool adjustLineEnding)
        {
            if (_directText)
            {
                var direct = new DirectTextBlock
                {
                    AdjustLineEnding = adjustLineEnding,
                    IsSelectionEnabled = true
                };

                direct.ShowHideSkeleton(_context.IsSkeletonVisible);
                direct.TextEntityClick += Block_TextEntityClick;

                return direct;
            }

            var block = new FormattedTextBlock
            {
                AutoFontSize = true,
                AdjustLineEnding = adjustLineEnding,
                TextAlignment = TextAlignment.DetectFromContent,
                TextReadingOrder = TextReadingOrder.UseFlowDirection,
            };

            block.ShowHideSkeleton(_context.IsSkeletonVisible);

            block.TextEntityClick += Block_TextEntityClick;

            // Extended: native selection off (so the inner RichTextBlock doesn't capture
            // the pointer and fight the manager), driven by _selectionManager, with the
            // I-beam handled manually by FormattedTextBlock.
            block.TextSelection = TextSelectionMode.Extended;

            return block;
        }

        // The same style in the flavour of the engine that wears it: one Style targets one
        // type, so however alike the setters are, the two cannot share a resource.
        private void ApplyStyle(FrameworkElement text, string inline, string direct)
        {
            var style = GetStyle(text is DirectTextBlock ? direct : inline);
            if (style != null)
            {
                text.Style = style;
            }
        }

        private static Style GetStyle(string key)
        {
            return BootStrapper.Current.Resources.TryGetValue(key, out var value) ? value as Style : null;
        }

        private const string InfoCaptionStyle = "InfoCaptionFormattedTextBlockStyle";
        private const string InfoCaptionDirectStyle = "InfoCaptionDirectTextBlockStyle";

        private const string PullquoteCreditStyle = "PullquoteCreditStyle";
        private const string PullquoteCreditDirectStyle = "PullquoteCreditDirectTextBlockStyle";

        // Only the inline engine has this, and every text in a page turns it off: a page reads
        // at the sizes it sets, not at the one the chat is set to. The direct engine has no
        // such switch - a block draws at the size it was given, which is the same thing.
        private static void SetAutoFontSize(ITextPresenter text, bool value)
        {
            if (text is FormattedTextBlock block)
            {
                block.AutoFontSize = value;
            }
        }

        // A FormattedText rather than a RichText: the one text in a page not written as rich
        // text is a preformatted block, which is one code entity over the whole of it.
        private void SetText(ITextPresenter text, FormattedText formatted)
        {
            if (text is DirectTextBlock direct)
            {
                direct.SetText(_context.ClientService, TextStyleRun.GetText(formatted));
            }
            else if (text is FormattedTextBlock block)
            {
                block.SetText(_context.ClientService, formatted);
            }
        }

        private void Block_TextEntityClick(object sender, TextEntityClickEventArgs e)
        {
            if (e.Type is TextEntityTypeTextUrl textUrl && textUrl.Url.StartsWith("#"))
            {
                // An in-page anchor never leaves the page, so it's handled here rather
                // than by the host.
                if (_anchors.TryGetValue(textUrl.Url.TrimStart('#'), out Border anchor))
                {
                    anchor.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.0 });
                }
            }
            else
            {
                _context.TextEntityClick(e);
            }
        }

        private FrameworkElement ProcessCaption(PageBlockCaption caption)
        {
            var textEmpty = PageBlockHelper.IsEmpty(caption?.Text);
            var citeEmpty = PageBlockHelper.IsEmpty(caption?.Credit);

            if (textEmpty && citeEmpty)
            {
                return null;
            }

            var textBlock = CreateTextBlock(true);
            textBlock.SetText(_context.ClientService, textEmpty
                ? caption.Credit
                : citeEmpty
                ? caption.Text
                : new RichTexts([caption.Text, new RichTextPlain("\n"), caption.Credit]));

            // The caption rather than either text: one block shows both, and which of them a
            // selection is in is decided where the quote is made.
            SetQuoteSource(textBlock, caption);

            return textBlock as FrameworkElement;
        }

        private FrameworkElement WithCaption(FrameworkElement content, PageBlockCaption caption, double inset, HorizontalAlignment alignment = HorizontalAlignment.Stretch)
        {
            var text = ProcessCaption(caption);
            if (text == null)
            {
                return content;
            }

            text.Margin = new Thickness(inset, 8, 0, 0);

            var panel = new StackPanel
            {
                HorizontalAlignment = alignment
            };

            panel.Children.Add(content);
            panel.Children.Add(text);

            return panel;
        }

        // The message content controls limit their own size for a bubble, which a page does not.
        private static void SetMediaLayout(FrameworkElement content, HorizontalAlignment alignment)
        {
            content.HorizontalAlignment = alignment;
            content.ClearValue(FrameworkElement.MaxWidthProperty);
            content.ClearValue(FrameworkElement.MaxHeightProperty);
        }

        private FrameworkElement ProcessUnsupported()
        {
            // The prompt needs a message only to reach the client service: without one it
            // can't tell a sideloaded build (cloud update) from a Store one.
            var content = new MessageUnsupportedContent(true);
            content.UpdateMessage(_context.CreateMessage(0, new MessageUnsupported()));

            return content;
        }

        private FrameworkElement ProcessPreformatted(PageBlockPreformatted block)
        {
            object content;
            string language = null;

            if (block.Text is RichTextPlain plain && !string.IsNullOrEmpty(block.Language))
            {
                language = block.Language;

                var textBlock = CreateTextBlock(false);
                SetText(textBlock, new FormattedText(plain.Text, new[] { new TextEntity(0, plain.Text.Length, new TextEntityTypePreCode(language)) }));
                SetQuoteSource(textBlock, plain);

                content = textBlock;
            }
            else
            {
                content = ProcessText(block, false, false);
            }

            if (content == null)
            {
                return null;
            }

            return new BlockQuote
            {
                Glyph = Icons.CodeFilled16,
                LanguageName = language,
                Content = content,
                Padding = new Thickness(8, 4, 24, 6)
            };
        }

        private FrameworkElement ProcessDivider(PageBlockDivider block)
        {
            return new Rectangle
            {
                Style = GetStyle("BlockDividerStyle")
            };
        }

        private FrameworkElement ProcessList(PageBlockList block)
        {
            var panel = new Grid();
            panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto), MinWidth = 24 });
            panel.ColumnDefinitions.Add(new ColumnDefinition());

            panel.RowSpacing = 4;

            var row = 0;

            foreach (var item in block.Items)
            {
                // TODO: checkbox label here would need to be aligned to the baseline of the RichTextBlock,
                // but this isn't really possible by just using XAML.
                FrameworkElement label;
                if (item.HasCheckbox)
                {
                    label = new CheckBox
                    {
                        IsChecked = item.IsChecked,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, -6, 4, 4),
                        Padding = new Thickness(0),
                        MinWidth = 0,
                        MinHeight = 0
                    };
                }
                else
                {
                    label = new TextBlock
                    {
                        Text = item.Label,
                        TextAlignment = TextAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 0, 8, 0)
                    };
                }

                var stack = new StackPanel();
                AppendBlocks(stack, item.Blocks, block);

                Grid.SetRow(label, row);
                Grid.SetRow(stack, row);
                Grid.SetColumn(stack, 1);

                panel.RowDefinitions.Add(1, GridUnitType.Auto);
                panel.Children.Add(label);
                panel.Children.Add(stack);

                row++;
            }

            return panel;
        }

        private FrameworkElement ProcessBlockquote(PageBlock block, Vector<PageBlock> blocks, bool expandable = false)
        {
            Panel content = expandable
                ? new TrimmableBlockPanel { MaxLines = 3 }
                : new StackPanel();

            AppendBlocks(content, blocks, block);

            var caption = ProcessText(block, true, false);
            if (caption != null)
            {
                content.Children.Add(caption);
            }

            return new BlockQuote
            {
                Glyph = Icons.QuoteBlockFilled16,
                IsExpandable = expandable,
                Content = content,
                Padding = new Thickness(8, 4, 24, 6)
            };
        }

        private FrameworkElement ProcessDocument(PageBlockDocument block)
        {
            var message = _context.CreateMessage(block.Document.DocumentValue.Id, new MessageDocument(block.Document, string.Empty.AsFormattedText()));
            var content = new DocumentContent(message);
            content.Padding = new Thickness();
            SetMediaLayout(content, HorizontalAlignment.Left);

            return WithCaption(content, block.Caption, 0);
        }

        private FrameworkElement ProcessButtonRow(PageBlockButtonRow block)
        {
            var element = new Grid
            {
                ColumnSpacing = 4,
                HorizontalAlignment = block.Align switch
                {
                    PageBlockHorizontalAlignmentLeft => HorizontalAlignment.Left,
                    PageBlockHorizontalAlignmentCenter => HorizontalAlignment.Center,
                    PageBlockHorizontalAlignmentRight => HorizontalAlignment.Right,
                    _ => HorizontalAlignment.Stretch
                }
            };

            var column = 0;

            foreach (var button in block.Buttons)
            {
                var content = CreateInlineButton(button);
                element.Children.Add(content);
                element.ColumnDefinitions.Add(new ColumnDefinition());

                Grid.SetColumn(content, column++);
            }

            return element;
        }

        private ReplyMarkupInlineButton CreateInlineButton(InlineButton button)
        {
            var element = new ReplyMarkupInlineButton
            {
                // The label is the button's own content, so unlike the page text around
                // it, it *is* rendered here — it's just never harvested as page text.
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(16),
                Tag = button
            };

            // Null label: the content is the FormattedTextBlock above, so the button keeps
            // its RichText formatting. Everything else — the type glyph, the emoji icon,
            // the ButtonStyle colour — comes from the same place an inline keyboard gets
            // it, so the two can't drift apart.
            element.SetButton(_context.ClientService, null, 0, button.Style, button.Type);
            element.Click += InlineButton_Click;

            if (button.Text is RichTextPlain plain)
            {
                element.Content = plain.Text;
            }
            else if (_directText)
            {
                // A Panel inherits nothing, so what the button would have passed down is
                // handed over instead.
                var block = new DirectTextBlock
                {
                    Foreground = element.Foreground,
                    IconForeground = element.Foreground
                };

                block.SetText(_context.ClientService, button.Text);
                element.Content = block;
            }
            else
            {
                var block = new FormattedTextBlock
                {
                    AutoFontSize = true,
                    TextAlignment = TextAlignment.DetectFromContent,
                    TextReadingOrder = TextReadingOrder.UseFlowDirection,
                    TextSelection = TextSelectionMode.Disabled,
                };

                block.IconForeground = element.Foreground;
                block.SetText(_context.ClientService, button.Text);

                element.Content = block;
            }

            return element;
        }

        private void InlineButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: InlineButton button })
            {
                return;
            }

            _context.OpenInlineButton(button);
        }

        private FrameworkElement ProcessPullquote(PageBlockPullQuote block)
        {
            var content = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var background = new Grid
            {
                Style = GetStyle("BlockPullquoteStyle"),
                Opacity = 0.1,
                CornerRadius = new CornerRadius(8)
            };

            content.ColumnDefinitions.Add(1, GridUnitType.Auto);
            content.ColumnDefinitions.Add(1, GridUnitType.Star);
            content.ColumnDefinitions.Add(1, GridUnitType.Auto);
            content.RowDefinitions.Add(1, GridUnitType.Auto);
            content.RowDefinitions.Add(1, GridUnitType.Auto);

            Grid.SetColumnSpan(background, 3);
            Grid.SetRowSpan(background, 3);

            content.Children.Add(background);

            var quoteTop = new TextBlock
            {
                Text = Icons.QuoteBlockOpenFilled16,
                Style = GetStyle("BlockPullquoteIconStyle"),
                FontFamily = BootStrapper.Current.Resources["SymbolThemeFontFamily"] as FontFamily,
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(4)
            };

            var quoteBottom = new TextBlock
            {
                Text = Icons.QuoteBlockFilled16,
                Style = GetStyle("BlockPullquoteIconStyle"),
                FontFamily = BootStrapper.Current.Resources["SymbolThemeFontFamily"] as FontFamily,
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(4),
            };

            Grid.SetColumn(quoteBottom, 2);

            content.Children.Add(quoteTop);
            content.Children.Add(quoteBottom);

            var text = ProcessText(block, false, false);
            if (text != null)
            {
                Grid.SetColumn(text, 1);

                text.Margin = new Thickness(4, 6, 4, 8);
                content.Children.Add(text);
            }

            var caption = ProcessText(block, true, false);
            if (caption != null)
            {
                Grid.SetColumnSpan(caption, 3);
                Grid.SetRow(caption, 1);

                ApplyStyle(caption, PullquoteCreditStyle, PullquoteCreditDirectStyle);
                caption.Margin = new Thickness(8, -4, 8, 8);
                content.Children.Add(caption);
            }

            return content;
        }

        private FrameworkElement ProcessPhoto(PageBlockPhoto block, PageBlock parent)
        {
            if (block.Photo == null)
            {
                return null;
            }

            // No gallery item is built here: the gallery is assembled from the blocks when
            // one is tapped (MessageDelegate.OpenPageBlockMedia), so there is no parallel
            // list to keep in sync with what's on screen.
            var message = _context.CreateMessage(0, new MessagePhoto(block.Photo, null, null, false, block.HasSpoiler, false));
            var content = new PhotoContent(message, album: parent is PageBlockCollage);
            SetMediaLayout(content, parent is PageBlockCollage or PageBlockSlideshow ? HorizontalAlignment.Stretch : HorizontalAlignment.Center);

            return WithCaption(content, block.Caption, 12, HorizontalAlignment.Center);
        }

        private FrameworkElement ProcessVideo(PageBlockVideo block, PageBlock parent)
        {
            if (block.Video == null)
            {
                return null;
            }

            // See ProcessPhoto: the gallery is built on tap, not collected here.
            var message = _context.CreateMessage(0, new MessageVideo(block.Video, Array.Empty<AlternativeVideo>(), Array.Empty<VideoStoryboard>(), null, 0, null, false, block.HasSpoiler, false));
            var content = new VideoContent(message, album: parent is PageBlockCollage);
            SetMediaLayout(content, parent is PageBlockCollage or PageBlockSlideshow ? HorizontalAlignment.Stretch : HorizontalAlignment.Center);

            return WithCaption(content, block.Caption, 12, HorizontalAlignment.Center);
        }

        private FrameworkElement ProcessAnimation(PageBlockAnimation block)
        {
            if (block.Animation == null)
            {
                return null;
            }

            // See ProcessPhoto: the gallery is built on tap, not collected here.
            var message = _context.CreateMessage(0, new MessageAnimation(block.Animation, null, false, block.HasSpoiler, false));
            var content = new AnimationContent(message);
            SetMediaLayout(content, HorizontalAlignment.Center);

            return WithCaption(content, block.Caption, 12, HorizontalAlignment.Center);
        }

        private FrameworkElement ProcessAudio(PageBlockAudio block)
        {
            var message = _context.CreateMessage(block.Audio.AudioValue.Id, new MessageAudio(block.Audio, string.Empty.AsFormattedText()));
            var content = new AudioContent(message);
            content.Padding = new Thickness();
            SetMediaLayout(content, HorizontalAlignment.Left);

            return WithCaption(content, block.Caption, 0);
        }

        private FrameworkElement ProcessVoiceNote(PageBlockVoiceNote block)
        {
            var message = _context.CreateMessage(block.VoiceNote.Voice.Id, new MessageVoiceNote(block.VoiceNote, string.Empty.AsFormattedText(), true));
            var content = new VoiceNoteContent(message);
            content.Padding = new Thickness();
            SetMediaLayout(content, HorizontalAlignment.Left);

            return WithCaption(content, block.Caption, 0);
        }

        private FrameworkElement ProcessEmbed(PageBlockEmbedded block)
        {
            var element = new StackPanel();

            var view = new WebViewer();

            void loaded(object sender, RoutedEventArgs e)
            {
                view.Loaded -= loaded;

                // TODO: auto-size, and AllowScrolling
                if (!string.IsNullOrEmpty(block.Html))
                {
                    view.NavigateToString(block.Html.Replace("src=\"//", "src=\"https://"));
                }
                else if (!string.IsNullOrEmpty(block.Url))
                {
                    view.Navigate(block.Url);
                }
            }

            void unloaded(object sender, RoutedEventArgs e)
            {
                view.Unloaded -= unloaded;
                view.Close();
            }

            view.Loaded += loaded;
            view.Unloaded += unloaded;

            var ratio = new AspectView();
            ratio.MaxWidth = block.Width;
            ratio.MaxHeight = block.Height;
            ratio.Constraint = new Size(block.Width, block.Height);
            ratio.Children.Add(view);

            element.Children.Add(ratio);

            var caption = ProcessCaption(block.Caption);
            if (caption != null)
            {
                caption.Margin = new Thickness(12, 8, 0, 0);
                element.Children.Add(caption);
            }

            return element;
        }

        private FrameworkElement ProcessSlideshow(PageBlockSlideshow block)
        {
            object constraint = null;

            var items = new List<FrameworkElement>();
            foreach (var item in block.Blocks)
            {
                var child = ProcessBlock(item, block);
                if (child != null)
                {
                    child.Tag = item;
                    child.HorizontalAlignment = HorizontalAlignment.Stretch;
                    child.ClearValue(FrameworkElement.MaxWidthProperty);
                    child.ClearValue(FrameworkElement.MaxHeightProperty);

                    items.Add(child);

                    constraint ??= item switch
                    {
                        PageBlockPhoto photo => photo.Photo,
                        PageBlockVideo video => video.Video,
                        _ => null
                    };
                }
            }

            var flip = new FlipView
            {
                ItemsSource = items,
                CornerRadius = new CornerRadius()
            };

            var pager = new PipsPager
            {
                NumberOfPages = items.Count,
                CornerRadius = new CornerRadius(0),
                RequestedTheme = ElementTheme.Dark,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
            };

            pager.SetBinding(PipsPager.SelectedPageIndexProperty, new Binding
            {
                Path = new PropertyPath("SelectedIndex"),
                Source = flip,
                Mode = BindingMode.TwoWay
            });

            var content = new AspectView
            {
                Constraint = constraint,
                MaxHeight = 432,
            };

            content.Children.Add(flip);
            content.Children.Add(pager);

            return WithCaption(content, block.Caption, 12, HorizontalAlignment.Center);
        }

        public sealed partial class PageBlockCollageContent : Grid
        {
            private readonly PageBlockCollageAlbum _collage;

            private class PageBlockCollageAlbum : MessageAlbumBase
            {
                private readonly PageBlockCollage _collage;

                public PageBlockCollageAlbum(PageBlockCollage collage)
                {
                    _collage = collage;
                }

                protected override IEnumerable<Size> GetSizes()
                {
                    foreach (var block in _collage.Blocks)
                    {
                        if (block is PageBlockPhoto photoMedia && photoMedia.Photo != null)
                        {
                            yield return GetClosestPhotoSizeWithSize(photoMedia.Photo.Sizes, 1280, false);
                        }
                        else if (block is PageBlockVideo videoMedia && videoMedia.Video != null)
                        {
                            if (videoMedia.Video.Width != 0 && videoMedia.Video.Height != 0)
                            {
                                yield return new Size(videoMedia.Video.Width, videoMedia.Video.Height);
                            }
                            else if (videoMedia.Video.Thumbnail != null)
                            {
                                yield return new Size(videoMedia.Video.Thumbnail.Width, videoMedia.Video.Thumbnail.Height);
                            }
                        }
                        else
                        {
                            // We are returning a random size, it's still better than NaN.
                            yield return new Size(1280, 1280);
                        }
                    }
                }
            }

            public PageBlockCollageContent(PageBlockCollage collage)
            {
                _collage = new PageBlockCollageAlbum(collage);
            }

            private (Rect[], Size) _positions;

            protected override Size MeasureOverride(Size availableSize)
            {
                var positions = _collage.GetPositionsForWidth(availableSize.Width, true);

                for (int i = 0; i < Math.Min(positions.Item1.Length, Children.Count); i++)
                {
                    Children[i].Measure(positions.Item1[i].ToSize());
                }

                _positions = positions;
                return positions.Item2;
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                var positions = _positions;
                if (positions.Item1 == null || positions.Item1.Length == 1)
                {
                    return base.ArrangeOverride(finalSize);
                }

                for (int i = 0; i < Math.Min(positions.Item1.Length, Children.Count); i++)
                {
                    Children[i].Arrange(positions.Item1[i]);
                }

                return finalSize;
            }
        }

        private FrameworkElement ProcessCollage(PageBlockCollage block)
        {
            var content = new PageBlockCollageContent(block);

            foreach (var item in block.Blocks)
            {
                var child = ProcessBlock(item, block);
                if (child != null)
                {
                    child.Tag = item;
                    content.Children.Add(child);
                }
            }

            return WithCaption(content, block.Caption, 12);
        }

        private FrameworkElement ProcessEmbedPost(PageBlockEmbeddedPost block)
        {
            var element = new StackPanel { Style = GetStyle("BlockEmbedPostStyle") };

            var header = new Grid();
            header.RowDefinitions.Add(1, GridUnitType.Auto);
            header.RowDefinitions.Add(1, GridUnitType.Auto);
            header.ColumnDefinitions.Add(1, GridUnitType.Auto);
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.Margin = new Thickness(HorizontalPadding, 0, 0, 0);

            var photo = block.AuthorPhoto;
            if (photo != null)
            {
                var ellipse = new Ellipse();
                ellipse.Width = 36;
                ellipse.Height = 36;
                ellipse.Margin = new Thickness(0, 0, HorizontalPadding, 0);
                Grid.SetRowSpan(ellipse, 2);

                header.Children.Add(ellipse);
            }

            var textAuthor = new TextBlock();
            textAuthor.Text = block.Author;
            textAuthor.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(textAuthor, 1);
            Grid.SetRow(textAuthor, 0);

            var textDate = new TextBlock();
            textDate.Text = Formatter.ToLocalTime(block.Date).ToString("dd MMMM yyyy");
            textDate.VerticalAlignment = VerticalAlignment.Top;
            textDate.Style = GetStyle("InfoCaptionTextBlockStyle");
            Grid.SetColumn(textDate, 1);
            Grid.SetRow(textDate, 1);

            header.Children.Add(textAuthor);
            header.Children.Add(textDate);

            element.Children.Add(header);

            PageBlock previousBlock = null;
            foreach (var subBlock in block.Blocks)
            {
                var subLayout = ProcessBlock(subBlock, block);
                if (subLayout != null)
                {
                    var padding = subBlock is PageBlockTable ? 0 : HorizontalPadding;

                    subLayout.Margin = new Thickness(padding, SpacingAboveBlock(previousBlock, subBlock), padding, SpacingBelowBlock(subBlock));
                    subLayout.Tag = subBlock;
                    element.Children.Add(subLayout);

                    if (!IsInvisible(subBlock))
                    {
                        previousBlock = subBlock;
                    }
                }
            }

            return element;
        }

        private FrameworkElement ProcessAnchor(PageBlockAnchor block)
        {
            var element = new Border { Tag = block };
            _anchors[block.Name] = element;

            return element;
        }

        // A "full media" block: edge-to-edge media with no caption. These bleed to
        // the content edges, so they get no top margin as the first block and no
        // bottom margin as the last block.
        private static bool IsFullMedia(PageBlock block)
        {
            return block is PageBlockAnimation { Caption: null }
                or PageBlockCollage { Caption: null }
                or PageBlockMap { Caption: null }
                or PageBlockPhoto { Caption: null }
                or PageBlockSlideshow { Caption: null }
                or PageBlockVideo { Caption: null };
        }

        // Recomputes the margins of a message's own blocks from their neighbours, after each diff: a
        // single change can affect the previous block, the next one, and the first and last edges.
        // The panel is kept 1:1 with the blocks by the diff, which stands a Border in for a block
        // that renders nothing.
        public void UpdateSpacing(Panel panel, Vector<PageBlock> blocks)
        {
            var count = Math.Min(blocks.Count, panel.Children.Count);

            PageBlock previousBlock = null;
            for (int i = 0; i < count; i++)
            {
                if (panel.Children[i] is not FrameworkElement element)
                {
                    continue;
                }

                var block = blocks[i];
                var margin = MarginForBlock(previousBlock, block);

                if (i == 0)
                {
                    margin.Top = block is PageBlockAudio ? 4 : 0;
                }

                if (i == count - 1 && block is not PageBlockDivider && !IsFullMedia(block))
                {
                    margin.Bottom = 6;
                }

                element.Margin = margin;
                element.Tag = block;

                if (!IsInvisible(block))
                {
                    previousBlock = block;
                }
            }
        }

        // The blocks inside another one, spaced as a message's own but flush with the edges. One that
        // renders nothing is left out, so the spacing and the Tag go by what was added.
        private void AppendBlocks(Panel panel, Vector<PageBlock> blocks, PageBlock parent)
        {
            var first = true;

            PageBlock previousBlock = null;
            foreach (var block in blocks)
            {
                var element = ProcessBlock(block, parent);
                if (element == null)
                {
                    continue;
                }

                element.Margin = new Thickness(0, first ? 0 : SpacingAboveBlock(previousBlock, block), 0, SpacingBelowBlock(block));
                element.Tag = block;

                panel.Children.Add(element);
                first = false;

                if (!IsInvisible(block))
                {
                    previousBlock = block;
                }
            }
        }

        /// <summary>
        /// The margin of a host's own block below another one, the edges of the content aside.
        /// </summary>
        public Thickness MarginForBlock(PageBlock upper, PageBlock block)
        {
            var padding = PaddingForBlock(block);
            return new Thickness(padding, SpacingAboveBlock(upper, block), padding, SpacingBelowBlock(block));
        }

        /// <summary>
        /// Whether a block has nothing to see, so that the spacing goes by the ones around it.
        /// </summary>
        public static bool IsInvisible(PageBlock block)
        {
            return block is PageBlockAnchor or PageBlockChatLink;
        }

        private double SpacingAboveBlock(PageBlock upper, PageBlock lower)
        {
            return (upper, lower) switch
            {
                (_, PageBlockAnchor or PageBlockChatLink) => 0,
                (PageBlockParagraph, PageBlockParagraph) => ParagraphSpacing,
                (PageBlockButtonRow, PageBlockButtonRow) => 4,
                (_, PageBlockDivider) => 12,
                _ => 8
            };
        }

        private static double SpacingBelowBlock(PageBlock block)
        {
            return block is PageBlockDivider ? 4 : 0;
        }

        private double PaddingForBlock(PageBlock block)
        {
            // A table insets its own grid, so that it scrolls up to the edges.
            return block is PageBlockCover or PageBlockMap or
                PageBlockPhoto or PageBlockVideo or
                PageBlockCollage or PageBlockSlideshow or PageBlockChatLink or
                PageBlockTable
                ? 0
                : HorizontalPadding;
        }
    }
}
