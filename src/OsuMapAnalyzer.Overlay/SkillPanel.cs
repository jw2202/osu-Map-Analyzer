using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using OsuMapAnalyzer.Engine;
using OsuMapAnalyzer.Memory;

namespace OsuMapAnalyzer.Overlay;

/// <summary>
/// What the overlay draws. Everything is laid out in lazer's UI units and the panel is scaled as a whole, so it
/// keeps its proportions relative to the game at any window size or UI scale.
/// </summary>
/// <remarks>
/// Collapsed, only the radar shows, semi-transparent. Expanded, a backing panel unfolds downwards from the
/// radar and the breakdown appears on it as it goes: one heading per group of indicators and under it each
/// indicator with its measured value, a bar and a number. Folding back is the same in reverse.
///
/// The radar and the bars share one scale for all maps: how much of something a map has compared with every
/// reference map, easy or hard. A map from a lower-rated pool therefore draws a smaller shape than one from
/// a higher-rated pool. What the star rating would lead one to expect is marked on that scale: the dashed
/// outline of the radar and the tick on each bar are where maps of similar star rating usually are. The
/// number at the end of a row is the map's rank among those similar maps.
/// </remarks>
internal sealed class SkillPanel : Canvas
{
    public const double PanelWidth = 227;
    public const double CollapsedHeight = 115.5;

    /// <summary>How long the panel takes to unfold or to fold back.</summary>
    public const double TransitionMilliseconds = 200;

    private const int animation_frame_rate = 240;

    private const double collapsed_radar_opacity = 0.6;

    // The backing panel is fully there once this much of the way open, so that what one sees for the rest
    // of the way is the panel growing, not something fading.
    private const double backing_fade_share = 0.3;

    /// <summary>
    /// How far open the panel is: 0 is the bare radar, 1 the whole panel. Everything that changes between
    /// the two follows from this one number, whether it is animated here or set step by step from outside.
    /// </summary>
    public static readonly DependencyProperty ExpansionProperty = DependencyProperty.Register(
        nameof(Expansion),
        typeof(double),
        typeof(SkillPanel),
        new PropertyMetadata(0.0, (panel, _) => ((SkillPanel)panel).applyExpansion()));

    private const double radar_centre_x = PanelWidth / 2;
    private const double radar_centre_y = 60;
    private const double radar_radius = 38;

    // An axis with nothing on it still gets a little radius so the shape never collapses into a line.
    private const double radar_minimum = 0.06;

    // From this percentile (among maps of similar star rating) on a row is emphasised: the map has far more of
    // it than its star rating suggests.
    private const double standout_percentile = 0.9;

    // Text of at least this many pixels is drawn with its strokes fitted to the pixels (see SetTextScale).
    // Below it the letters have too few pixels for that and run into each other, so smaller text keeps
    // the smooth rendering, which is soft but evenly spaced.
    private const double sharp_text_from_pixels = 10;

    private const double content_left = 10;
    private const double content_width = PanelWidth - 2 * content_left;
    private const double header_top = 116;
    private const double details_top = 131;
    private const double heading_height = 15;
    private const double row_height = 12;
    private const double caption_height = 21;
    private const double bottom_padding = 5;

    private const double row_indent = 9;
    private const double label_width = 78;
    private const double value_width = 40;
    private const double percentile_width = 19;
    private const double track_gap = 6;
    private const double track_width = content_width - row_indent - label_width - value_width - track_gap - percentile_width;

    private static readonly Indicator[] indicators = Enum.GetValues<Indicator>();
    private static readonly IndicatorGroup[] groups = Enum.GetValues<IndicatorGroup>();
    private static readonly RadarAxis[] axes = Enum.GetValues<RadarAxis>();

    public static readonly double ExpandedHeight =
        details_top + groups.Length * heading_height + indicators.Length * row_height + caption_height + bottom_padding;

    private static readonly FontFamily font = new FontFamily("Segoe UI");

    // Fitted to the pixels, regular text has strokes a single pixel thin, which looks faint over a game's
    // background. The next weight the font has is only a little heavier at these sizes, so that is what
    // ordinary text is set in; what is to stand out from it takes the weight after that.
    private static readonly FontWeight text_weight = FontWeights.SemiBold;
    private static readonly FontWeight strong_text_weight = FontWeights.Bold;

    private static readonly Brush text_brush = brush(255, 242, 242, 242);
    private static readonly Brush secondary_text_brush = brush(255, 176, 176, 184);
    private static readonly Brush muted_text_brush = brush(255, 128, 128, 138);
    private static readonly Brush outline_brush = brush(200, 255, 255, 255);
    private static readonly Brush grid_brush = brush(90, 255, 255, 255);
    private static readonly Brush expected_brush = brush(170, 255, 255, 255);
    private static readonly Brush radar_backing_brush = brush(80, 0, 0, 0);
    private static readonly Brush shape_fill_brush = brush(70, 255, 255, 255);
    private static readonly Brush track_brush = brush(46, 255, 255, 255);
    private static readonly Brush panel_brush = brush(250, 20, 20, 28);
    private static readonly Brush panel_border_brush = brush(40, 255, 255, 255);

    private static readonly Dictionary<IndicatorGroup, Color> group_colours = new Dictionary<IndicatorGroup, Color>
    {
        [IndicatorGroup.Aim] = Color.FromRgb(0x39, 0x87, 0xE5),
        [IndicatorGroup.Tapping] = Color.FromRgb(0xD9, 0x59, 0x26),
        [IndicatorGroup.Sliders] = Color.FromRgb(0xD5, 0x51, 0x81),
        [IndicatorGroup.Reading] = Color.FromRgb(0x19, 0x9E, 0x70),
    };

    private readonly Border background;
    private readonly Canvas radar;
    private readonly Polygon shape;
    private readonly Polygon expectedShape;
    private readonly Grid header;
    private readonly TextBlock summary;
    private readonly TextBlock status;
    private readonly StackPanel details;

    // Everything below the radar, cut off at the bottom edge of the backing panel while that is on its way.
    private readonly Canvas body;
    private readonly RectangleGeometry bodyClip = new RectangleGeometry();
    private readonly Dictionary<Indicator, (TextBlock Name, TextBlock Value, Border Fill, Border Expected, TextBlock Percentile)> rows = new Dictionary<Indicator, (TextBlock, TextBlock, Border, Border, TextBlock)>();

    // Every block of text, and the measures each was designed with in panel units (see SetTextScale).
    private readonly List<TextBlock> texts = new List<TextBlock>();
    private readonly (TextBlock Block, double Size, double Width, double Height, double LineHeight, Thickness Padding)[] textDesigns;
    private double textScale = double.NaN;
    private double textPixelsPerDip = double.NaN;

    public SkillPanel()
    {
        Width = PanelWidth;
        Height = ExpandedHeight;
        IsHitTestVisible = false;

        background = new Border
        {
            Width = PanelWidth,
            Height = ExpandedHeight,
            CornerRadius = new CornerRadius(8),
            Background = panel_brush,
            BorderBrush = panel_border_brush,
            BorderThickness = new Thickness(0.75),
        };
        Children.Add(background);

        shape = new Polygon
        {
            Stroke = text_brush,
            StrokeThickness = 1.3,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = shape_fill_brush,
        };

        // Where maps of similar star rating usually are; the shape is read against it.
        expectedShape = new Polygon
        {
            Stroke = expected_brush,
            StrokeThickness = 0.7,
            StrokeDashArray = new DoubleCollection { 3, 2 },
            StrokeLineJoin = PenLineJoin.Round,
        };

        radar = createRadar(shape, expectedShape);
        Children.Add(radar);

        // The star rating and mods take what the note on the right leaves, and are cut short rather than
        // running into it when many mods are selected.
        summary = text(9, text_brush, FontWeights.SemiBold);
        summary.TextTrimming = TextTrimming.CharacterEllipsis;

        status = text(8, secondary_text_brush);
        status.VerticalAlignment = VerticalAlignment.Bottom;
        status.Margin = new Thickness(6, 0, 0, 0);

        header = new Grid { Width = content_width };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(status, 1);
        header.Children.Add(summary);
        header.Children.Add(status);
        body = new Canvas { Width = PanelWidth, Height = ExpandedHeight, Clip = bodyClip };
        Children.Add(body);

        SetLeft(header, content_left);
        SetTop(header, header_top);
        body.Children.Add(header);

        details = new StackPanel { Width = content_width };

        foreach (IndicatorGroup group in groups)
        {
            details.Children.Add(createHeading(group));

            foreach (Indicator indicator in indicators.Where(i => i.Group() == group))
                details.Children.Add(createRow(indicator, group));
        }

        // Ten pixels on a window 1080 pixels high: the smallest size the sharp rendering works for.
        TextBlock caption = text(7.5, muted_text_brush);
        caption.Text = "bar: level among all maps · tick: typical for this ★\nnumber: rank among maps of similar ★ · D: circle diameter";
        caption.Height = caption_height;
        caption.LineHeight = 9;
        caption.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        caption.Padding = new Thickness(0, 3, 0, 0);
        details.Children.Add(caption);

        SetLeft(details, content_left);
        SetTop(details, details_top);
        body.Children.Add(details);

        textDesigns = texts.Select(block => (block, block.FontSize, block.Width, block.Height, block.LineHeight, block.Padding)).ToArray();
        SetTextScale(1, 1);

        SetProfile(null, Array.Empty<ModState>(), null);

        // Collapsed to begin with. Called directly: setting the value it already has would change nothing.
        applyExpansion();
    }

    public double Expansion
    {
        get => (double)GetValue(ExpansionProperty);
        set => SetValue(ExpansionProperty, value);
    }

    /// <summary>
    /// Tells the panel how large it is drawn, so that its text can be fitted to the pixels: the panel is
    /// laid out in its own units and scaled as a whole by whatever holds it, and scaled text comes out soft
    /// (and ragged at some scales). So every block of text undoes that scale for itself and takes a size
    /// that is a whole number of pixels instead, which lets WPF fit the strokes of the letters to the
    /// pixels ("display" formatting, which it only does well for text that is not scaled). The rest of the
    /// panel is scaled as before.
    /// </summary>
    /// <param name="scale">By how much the panel's holder scales it (its LayoutTransform).</param>
    /// <param name="pixelsPerDip">How many pixels one WPF unit is where the panel is drawn (1 at 96 DPI).</param>
    /// <returns>True if this changed anything.</returns>
    public bool SetTextScale(double scale, double pixelsPerDip)
    {
        if (scale == textScale && pixelsPerDip == textPixelsPerDip)
            return false;

        textScale = scale;
        textPixelsPerDip = pixelsPerDip;

        double pixelsPerUnit = scale * pixelsPerDip;

        var undo = new ScaleTransform(1 / scale, 1 / scale);
        undo.Freeze();

        foreach (var (block, size, width, height, lineHeight, padding) in textDesigns)
        {
            // Inside the block one unit is a WPF unit again: lengths are the designed ones times the scale.
            double pixels = Math.Max(1, Math.Round(size * pixelsPerUnit));

            block.LayoutTransform = undo;
            block.FontSize = pixels / pixelsPerDip;
            TextOptions.SetTextFormattingMode(block, pixels >= sharp_text_from_pixels ? TextFormattingMode.Display : TextFormattingMode.Ideal);
            block.Padding = new Thickness(padding.Left * scale, padding.Top * scale, padding.Right * scale, padding.Bottom * scale);

            if (!double.IsNaN(width))
                block.Width = width * scale;

            if (!double.IsNaN(height))
                block.Height = height * scale;

            if (!double.IsNaN(lineHeight))
                block.LineHeight = Math.Max(1, Math.Round(lineHeight * pixelsPerUnit)) / pixelsPerDip;
        }

        return true;
    }

    public void SetExpanded(bool expanded, bool animate)
    {
        double target = expanded ? 1 : 0;

        if (!animate)
        {
            SetExpansion(target);
            return;
        }

        // From wherever the panel is now, taking as much of the full time as there is way left to go.
        double current = Expansion;

        var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(TransitionMilliseconds * Math.Abs(target - current)))
        {
            EasingFunction = new CubicEase { EasingMode = target > current ? EasingMode.EaseOut : EasingMode.EaseInOut },
        };

        // Animations are stepped sixty times a second unless told otherwise, which looks coarse on a fast
        // monitor; this lets them keep up with whatever the screen can show.
        Timeline.SetDesiredFrameRate(animation, animation_frame_rate);

        BeginAnimation(ExpansionProperty, animation);
    }

    /// <summary>
    /// Sets how far open the panel is, at once. For drawing the transition picture by picture: the caller
    /// then moves it along with <see cref="Ease"/>, which is the curve the animation here follows too.
    /// </summary>
    public void SetExpansion(double amount)
    {
        BeginAnimation(ExpansionProperty, null);
        Expansion = Math.Clamp(amount, 0, 1);
    }

    /// <summary>
    /// How far along the panel is after a share <paramref name="time"/> (0 to 1) of a transition: opening
    /// it starts at once and slows into place, closing it starts and ends gently.
    /// </summary>
    public static double Ease(double time, bool opening)
    {
        time = Math.Clamp(time, 0, 1);

        if (opening)
            return 1 - Math.Pow(1 - time, 3);

        return time < 0.5 ? 4 * time * time * time : 1 - Math.Pow(-2 * time + 2, 3) / 2;
    }

    private void applyExpansion()
    {
        double amount = Math.Clamp(Expansion, 0, 1);
        double height = CollapsedHeight + (ExpandedHeight - CollapsedHeight) * amount;
        double backing = Math.Min(1, amount / backing_fade_share);

        // The backing panel grows downwards from the radar's box; what is on it shows as far as it reaches.
        background.Height = height;
        background.Opacity = backing;
        bodyClip.Rect = new Rect(0, 0, PanelWidth, Math.Max(0, height - 1));
        body.Opacity = amount;
        radar.Opacity = collapsed_radar_opacity + (1 - collapsed_radar_opacity) * backing;
    }

    /// <summary>Shows a result, or clears the panel and shows <paramref name="statusText"/> when there is none.</summary>
    public void SetProfile(MapProfile? profile, IReadOnlyList<ModState> mods, string? statusText)
    {
        if (profile == null)
        {
            // Nothing to show: say why (still analysing, not an osu! standard map ...) where the result would be.
            summary.Text = statusText ?? string.Empty;
            status.Text = string.Empty;
        }
        else
        {
            string modText = mods.Count == 0 ? string.Empty : "  " + string.Join(" ", mods.Select(describeMod));

            summary.Text = profile.StarRatingText + "★" + modText;
            status.Text = "vs. maps of similar ★";
        }

        foreach (Indicator indicator in indicators)
        {
            var row = rows[indicator];

            if (profile == null)
            {
                row.Value.Text = "-";
                row.Percentile.Text = string.Empty;
                row.Fill.Width = 0;
                row.Expected.Visibility = Visibility.Hidden;
                emphasise(row, false);
                continue;
            }

            double percentile = Math.Clamp(profile.Percentile(indicator), 0, 1);

            row.Value.Text = indicator.Format(profile[indicator]);
            row.Percentile.Text = Math.Round(percentile * 100).ToString("0", CultureInfo.InvariantCulture);
            row.Fill.Width = track_width * Math.Clamp(profile.Level(indicator), 0, 1);
            row.Expected.Margin = new Thickness(track_gap + track_width * Math.Clamp(profile.TypicalLevel(indicator), 0, 1) - row.Expected.Width / 2, 0, 0, 0);
            row.Expected.Visibility = Visibility.Visible;
            emphasise(row, percentile >= standout_percentile);
        }

        var points = new PointCollection(axes.Length);
        var expectedPoints = new PointCollection(axes.Length);

        if (profile != null)
        {
            // Every axis is a level among all reference maps, so harder maps draw bigger shapes. The dashed
            // outline is what maps of this star rating usually draw: whatever the rating does not explain
            // sticks out beyond it.
            for (int i = 0; i < axes.Length; i++)
            {
                points.Add(radarPoint(i, radiusOf(profile.Axis(axes[i]))));
                expectedPoints.Add(radarPoint(i, radiusOf(profile.TypicalAxis(axes[i]))));
            }
        }

        shape.Points = points;
        expectedShape.Points = expectedPoints;
    }

    private static double radiusOf(double level) => radar_radius * (radar_minimum + (1 - radar_minimum) * Math.Clamp(level, 0, 1));

    private static void emphasise((TextBlock Name, TextBlock Value, Border Fill, Border Expected, TextBlock Percentile) row, bool standsOut)
    {
        row.Name.Foreground = standsOut ? text_brush : secondary_text_brush;
        row.Value.Foreground = standsOut ? text_brush : secondary_text_brush;
        row.Percentile.Foreground = standsOut ? text_brush : secondary_text_brush;
        row.Percentile.FontWeight = standsOut ? strong_text_weight : text_weight;
        row.Fill.Opacity = standsOut ? 1 : 0.7;
    }

    // The game's own acronyms. A mod's acronym is a property that returns a constant, so it cannot be read
    // from the game's memory the way fields can; mods missing here are shown by name.
    private static readonly Dictionary<string, (string Acronym, double DefaultRate)> mod_acronyms = new Dictionary<string, (string, double)>
    {
        ["Easy"] = ("EZ", 1), ["NoFail"] = ("NF", 1), ["HalfTime"] = ("HT", 0.75), ["Daycore"] = ("DC", 0.75),
        ["HardRock"] = ("HR", 1), ["SuddenDeath"] = ("SD", 1), ["Perfect"] = ("PF", 1), ["DoubleTime"] = ("DT", 1.5), ["Nightcore"] = ("NC", 1.5),
        ["Hidden"] = ("HD", 1), ["Traceable"] = ("TC", 1), ["Flashlight"] = ("FL", 1), ["Blinds"] = ("BL", 1), ["StrictTracking"] = ("ST", 1),
        ["AccuracyChallenge"] = ("AC", 1), ["TargetPractice"] = ("TP", 1), ["DifficultyAdjust"] = ("DA", 1), ["Classic"] = ("CL", 1),
        ["Random"] = ("RD", 1), ["Mirror"] = ("MR", 1), ["Alternate"] = ("AL", 1), ["SingleTap"] = ("SG", 1),
        ["Autoplay"] = ("AT", 1), ["Cinema"] = ("CN", 1), ["Relax"] = ("RX", 1), ["Autopilot"] = ("AP", 1), ["SpunOut"] = ("SO", 1),
        ["WindUp"] = ("WU", 1), ["WindDown"] = ("WD", 1), ["TouchDevice"] = ("TD", 1),
    };

    // "OsuModDoubleTime" -> "DT", and "DT×1.3" when the rate is not the mod's usual one.
    private static string describeMod(ModState mod)
    {
        string name = mod.ShortName;
        int index = name.IndexOf("Mod", StringComparison.Ordinal);

        if (index >= 0)
            name = name.Substring(index + 3);

        double usualRate = 1;

        if (mod_acronyms.TryGetValue(name, out var known))
            (name, usualRate) = known;

        return mod.SpeedChange is double rate && Math.Abs(rate - usualRate) > 0.001
            ? name + "×" + rate.ToString("0.##", CultureInfo.InvariantCulture)
            : name;
    }

    private Canvas createRadar(Polygon shape, Polygon expectedShape)
    {
        var canvas = new Canvas { Width = PanelWidth, Height = CollapsedHeight };

        // The outer ring is the top of the scale: more of it than any reference map has.
        canvas.Children.Add(new Polygon
        {
            Points = ring(1),
            Stroke = outline_brush,
            StrokeThickness = 1,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = radar_backing_brush,
        });

        for (int i = 0; i < axes.Length; i++)
        {
            Point end = radarPoint(i, radar_radius);

            canvas.Children.Add(new Line
            {
                X1 = radar_centre_x,
                Y1 = radar_centre_y,
                X2 = end.X,
                Y2 = end.Y,
                Stroke = grid_brush,
                StrokeThickness = 0.6,
            });
        }

        canvas.Children.Add(shape);
        canvas.Children.Add(expectedShape);

        for (int i = 0; i < axes.Length; i++)
            canvas.Children.Add(createAxisLabel(i));

        return canvas;
    }

    private static PointCollection ring(double share) =>
        new PointCollection(Enumerable.Range(0, axes.Length).Select(i => radarPoint(i, radar_radius * share)));

    // Axis 0 points straight up; the rest follow clockwise.
    private static Point radarPoint(int axisIndex, double radius)
    {
        double angle = (-90 + 360.0 / axes.Length * axisIndex) * Math.PI / 180;
        return new Point(radar_centre_x + radius * Math.Cos(angle), radar_centre_y + radius * Math.Sin(angle));
    }

    private TextBlock createAxisLabel(int axisIndex)
    {
        const double width = 56;
        const double line_height = 10;

        Point anchor = radarPoint(axisIndex, radar_radius + 4);
        double horizontal = Math.Cos((-90 + 360.0 / axes.Length * axisIndex) * Math.PI / 180);
        double vertical = Math.Sin((-90 + 360.0 / axes.Length * axisIndex) * Math.PI / 180);

        TextBlock label = text(7.5, text_brush, text_weight);
        label.Text = axes[axisIndex].Label();
        label.Width = width;

        // Labels grow away from the radar: right of it on the right side, left on the left, centred at top and bottom.
        if (horizontal > 0.1)
        {
            label.TextAlignment = TextAlignment.Left;
            SetLeft(label, anchor.X);
        }
        else if (horizontal < -0.1)
        {
            label.TextAlignment = TextAlignment.Right;
            SetLeft(label, anchor.X - width);
        }
        else
        {
            label.TextAlignment = TextAlignment.Center;
            SetLeft(label, anchor.X - width / 2);
        }

        // -1 at the top (text sits above the anchor) to +1 at the bottom (text sits below it).
        SetTop(label, anchor.Y - line_height * (1 - vertical) / 2 - 1);
        return label;
    }

    /// <summary>A group of indicators: a coloured name tag.</summary>
    private Grid createHeading(IndicatorGroup group)
    {
        Color colour = group_colours[group];

        var heading = new Grid { Height = heading_height };

        TextBlock name = text(8, text_brush, FontWeights.SemiBold);
        name.Text = group.Label();

        heading.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(90, colour.R, colour.G, colour.B)),
            BorderBrush = new SolidColorBrush(colour),
            BorderThickness = new Thickness(0.75),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 0, 5, 0.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 1),
            Child = name,
        });

        return heading;
    }

    /// <summary>
    /// An indicator within a group: indented name, the measured value, a bar for its level among all maps
    /// with a tick where maps of similar star rating usually are, and the map's rank among those.
    /// </summary>
    private Grid createRow(Indicator indicator, IndicatorGroup group)
    {
        var colour = new SolidColorBrush(group_colours[group]);
        colour.Freeze();

        var row = new Grid { Height = row_height };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(row_indent) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(label_width) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(value_width) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(track_gap + track_width) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(percentile_width) });

        TextBlock name = text(8, secondary_text_brush, text_weight);
        name.Text = indicator.Label();
        name.VerticalAlignment = VerticalAlignment.Center;

        TextBlock value = text(8, secondary_text_brush, text_weight);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;

        var track = new Border
        {
            Width = track_width,
            Height = 3.5,
            CornerRadius = new CornerRadius(1.75),
            Background = track_brush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(track_gap, 0, 0, 0),
        };

        var fill = new Border
        {
            Width = 0,
            Height = 3.5,
            CornerRadius = new CornerRadius(1.75),
            Background = colour,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(track_gap, 0, 0, 0),
        };

        var expected = new Border
        {
            Width = 0.75,
            Height = 7,
            Background = expected_brush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(track_gap + track_width / 2 - 0.375, 0, 0, 0),
            Visibility = Visibility.Hidden,
        };

        TextBlock percentile = text(8, secondary_text_brush, text_weight);
        percentile.HorizontalAlignment = HorizontalAlignment.Right;
        percentile.VerticalAlignment = VerticalAlignment.Center;

        Grid.SetColumn(name, 1);
        Grid.SetColumn(value, 2);
        Grid.SetColumn(track, 3);
        Grid.SetColumn(fill, 3);
        Grid.SetColumn(expected, 3);
        Grid.SetColumn(percentile, 4);

        row.Children.Add(name);
        row.Children.Add(value);
        row.Children.Add(track);
        row.Children.Add(fill);
        row.Children.Add(expected);
        row.Children.Add(percentile);

        rows[indicator] = (name, value, fill, expected, percentile);
        return row;
    }

    /// <summary>A block of text of the given size in panel units (what it is drawn at: see SetTextScale).</summary>
    private TextBlock text(double size, Brush foreground, FontWeight? weight = null)
    {
        var block = new TextBlock
        {
            FontFamily = font,
            FontSize = size,
            Foreground = foreground,
            FontWeight = weight ?? FontWeights.Normal,
        };

        texts.Add(block);
        return block;
    }

    private static SolidColorBrush brush(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }
}
