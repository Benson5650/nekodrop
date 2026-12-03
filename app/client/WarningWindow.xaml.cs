// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Input;

namespace NekoDrop;

/// <summary>
/// The one warning surface for a file that cannot be sent: a folder or package,
/// a missing or non-regular object, an unreadable file, or two files with the
/// same name. It follows the app's card style instead of a Win32 message box.
/// </summary>
public partial class WarningWindow : Window
{
    public WarningWindow(string title, string lead, string body)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        LeadText.Text = lead;
        BodyText.Text = body;
        PillText.Text = L.T("dialog.warning");
        ConfirmButton.Content = L.T("dialog.confirm");
        RefreshThemeVisuals();
        Loaded += (_, _) =>
        {
            ClampToOwnerScreen();
            ConfirmButton.Focus();
        };
    }

    static readonly System.Windows.Media.Brush FluentAmberBg = Frozen(0xFF, 0xF4, 0xCE);
    static readonly System.Windows.Media.Brush FluentAmberText = Frozen(0x8A, 0x52, 0x00);
    static readonly System.Windows.Media.Brush FluentFolderFill = Frozen(0xFB, 0xE7, 0xA8);
    static readonly System.Windows.Media.Brush FluentFolderInk = Frozen(0x9D, 0x5D, 0x00);

    static System.Windows.Media.Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public void RefreshThemeVisuals()
    {
        var manga = Theme.Manga;
        CardShadow.Opacity = manga ? 0 : 0.22;
        TopAccentRow.Height = manga ? new GridLength(0) : new GridLength(4);
        TopAccentBar.Visibility = manga ? Visibility.Collapsed : Visibility.Visible;
        if (manga)
        {
            PillBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "WarnBg");
            PillText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Warn");
            WarnIconBox.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "WarnBg");
            FolderFillPath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AskDisc");
            FolderFillPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Frame");
            FolderCrease.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Frame");
            BadgeDisc.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Frame");
            BadgeStem.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "DialogSurface");
            BadgeDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "DialogSurface");
        }
        else
        {
            PillBadge.Background = FluentAmberBg;
            PillText.Foreground = FluentAmberText;
            WarnIconBox.Background = FluentAmberBg;
            FolderFillPath.Fill = FluentFolderFill;
            FolderFillPath.Stroke = FluentFolderInk;
            FolderCrease.Stroke = FluentFolderInk;
            BadgeDisc.Fill = FluentFolderInk;
            BadgeStem.Stroke = FluentAmberBg;
            BadgeDot.Fill = FluentAmberBg;
        }
    }

    internal static void Show(Window? owner, SendProblem problem) =>
        Show(owner, problem.Title, problem.Lead, problem.Body);

    internal static void Show(Window? owner, string title, string lead, string body)
    {
        var window = new WarningWindow(title, lead, body);
        if (owner is { IsVisible: true }) window.Owner = owner;
        window.ShowDialog();
    }

    /// <summary>
    /// CenterOwner centers on the panel, not on the monitor: a panel glued to
    /// the right edge would otherwise push the card partly off-screen. Clamp it
    /// inside the owner monitor's work area after the first layout.
    /// </summary>
    void ClampToOwnerScreen()
    {
        if (Owner is not { IsVisible: true } owner) return;
        var area = Native.WorkAreaOf(owner);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        var maxLeft = Math.Max(area.Left, area.Right - width);
        var maxTop = Math.Max(area.Top, area.Bottom - height);
        Left = Math.Min(Math.Max(Left, area.Left), maxLeft);
        Top = Math.Min(Math.Max(Top, area.Top), maxTop);
    }

    void HeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
