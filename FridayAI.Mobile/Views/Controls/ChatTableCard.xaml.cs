using FridayAI.Mobile.Models;

namespace FridayAI.Mobile.Views.Controls;

public partial class ChatTableCard : ContentView
{
    private const int MaxRenderedRows = 60;

    public static readonly BindableProperty TableProperty = BindableProperty.Create(
        nameof(Table),
        typeof(TableResultDto),
        typeof(ChatTableCard),
        default(TableResultDto),
        propertyChanged: OnTablePropertyChanged);

    public TableResultDto? Table
    {
        get => (TableResultDto?)GetValue(TableProperty);
        set => SetValue(TableProperty, value);
    }

    public ChatTableCard()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged -= OnRequestedThemeChanged;
            Application.Current.RequestedThemeChanged += OnRequestedThemeChanged;
        }
        RebuildTable(Table ?? BindingContext as TableResultDto);
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged -= OnRequestedThemeChanged;
        }
    }

    private void OnRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
            RebuildTable(Table ?? BindingContext as TableResultDto));
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        var model = Table ?? BindingContext as TableResultDto;
        RebuildTable(model);
    }

    private static void OnTablePropertyChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is ChatTableCard card)
        {
            card.RebuildTable(newValue as TableResultDto);
        }
    }

    private void RebuildTable(TableResultDto? table)
    {
        TableGrid.Children.Clear();
        TableGrid.ColumnDefinitions.Clear();
        TableGrid.RowDefinitions.Clear();

        if (table is null || table.Columns.Count == 0)
        {
            IsVisible = false;
            return;
        }

        IsVisible = true;
        TitleLabel.Text = string.IsNullOrWhiteSpace(table.Title) ? "Data Table" : table.Title;

        if (!string.IsNullOrWhiteSpace(table.SourceDescription))
        {
            SourceLabel.Text = table.SourceDescription;
            SourceLabel.IsVisible = true;
        }
        else
        {
            SourceLabel.IsVisible = false;
        }

        int colCount = table.Columns.Count;
        var colWidths = ComputeColumnWidths(table);
        for (int c = 0; c < colCount; c++)
        {
            TableGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(colWidths[c], GridUnitType.Absolute)));
        }

        bool isLight = MobileThemeColors.IsLight;
        var headerBg = isLight ? "#E0F2FE" : "#082F49";
        var headerText = isLight ? "#0369A1" : "#67E8F9";
        var rowEvenBg = isLight ? "#FFFFFF" : "#0B1120";
        var rowOddBg = isLight ? "#F8FAFC" : "#0F172A";
        var cellTextColor = isLight ? "#0F172A" : "#E2E8F0";

        // Row 0: Headers
        TableGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int c = 0; c < colCount; c++)
        {
            var headerCell = CreateCell(
                table.Columns[c],
                bgHex: headerBg,
                textHex: headerText,
                isBold: true,
                verticalPad: 8);
            Grid.SetRow(headerCell, 0);
            Grid.SetColumn(headerCell, c);
            TableGrid.Children.Add(headerCell);
        }

        // Rows 1..N
        int renderCount = Math.Min(table.Rows.Count, MaxRenderedRows);
        for (int r = 0; r < renderCount; r++)
        {
            TableGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var row = table.Rows[r];
            var bgHex = (r % 2 == 0) ? rowEvenBg : rowOddBg;

            for (int c = 0; c < colCount; c++)
            {
                var cellText = c < row.Count ? row[c] : string.Empty;
                var cellView = CreateCell(
                    cellText,
                    bgHex: bgHex,
                    textHex: cellTextColor,
                    isBold: c == 0,
                    verticalPad: 7);
                Grid.SetRow(cellView, r + 1);
                Grid.SetColumn(cellView, c);
                TableGrid.Children.Add(cellView);
            }
        }

        var footerParts = new List<string>();
        if (table.Rows.Count > renderCount)
            footerParts.Add($"Showing {renderCount} of {table.Rows.Count} rows");
        if (!string.IsNullOrWhiteSpace(table.FooterSummary))
            footerParts.Add(table.FooterSummary);

        bool hasFooterText = footerParts.Count > 0;
        bool showSwipeHint = colCount >= 3;

        FooterDivider.IsVisible = hasFooterText || showSwipeHint;
        FooterBar.IsVisible = hasFooterText || showSwipeHint;
        FooterLabel.Text = string.Join("  •  ", footerParts);
        FooterLabel.IsVisible = hasFooterText;
        SwipeHintLabel.IsVisible = showSwipeHint;
    }

    private static View CreateCell(string text, string bgHex, string textHex, bool isBold, double verticalPad)
    {
        var label = new Label
        {
            Text = string.IsNullOrEmpty(text) ? "—" : text,
            FontSize = 12,
            FontFamily = isBold ? "OpenSansSemibold" : "OpenSansRegular",
            TextColor = Color.FromArgb(textHex),
            LineBreakMode = LineBreakMode.WordWrap,
            VerticalTextAlignment = TextAlignment.Center
        };

        return new Border
        {
            BackgroundColor = Color.FromArgb(bgHex),
            StrokeThickness = 0,
            Padding = new Thickness(10, verticalPad),
            Content = label
        };
    }

    private static double[] ComputeColumnWidths(TableResultDto table)
    {
        int colCount = table.Columns.Count;
        var widths = new double[colCount];

        for (int c = 0; c < colCount; c++)
        {
            int maxLen = (table.Columns[c] ?? string.Empty).Length;
            int inspectRows = Math.Min(table.Rows.Count, 30);
            for (int r = 0; r < inspectRows; r++)
            {
                if (c < table.Rows[r].Count)
                {
                    int len = (table.Rows[r][c] ?? string.Empty).Length;
                    if (len > maxLen) maxLen = len;
                }
            }

            // Comfortable readable column width for touch portrait screens
            double minW = colCount <= 2 ? 128 : 92;
            double estimated = 28 + (maxLen * 7.2);
            widths[c] = Math.Clamp(estimated, minW, 210);
        }

        return widths;
    }
}

