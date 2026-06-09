using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace OverlayApp;

public partial class MainWindow : Window
{
    private const int OverlayWidth = 340;
    private const int OverlayHeight = 190;
    private const int EdgePadding = 18;
    private const int SwHide = 0;
    private const int MissingGameHideTicks = 3;
    private static readonly TimeSpan TopmostRefreshInterval = TimeSpan.FromMilliseconds(250);
    private static readonly SolidColorBrush PlayerDamageTrackBrush = new(System.Windows.Media.Color.FromArgb(0x78, 0x0C, 0x10, 0x18));
    private static readonly SolidColorBrush PlayerDamageBorderBrush = new(System.Windows.Media.Color.FromArgb(0x80, 0xE8, 0xF0, 0xFF));
    private static readonly SolidColorBrush PlayerDamageTextBrush = new(System.Windows.Media.Color.FromRgb(0xF8, 0xFB, 0xFF));
    private static readonly SolidColorBrush[] PlayerDamageBrushes =
    [
        new(System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30)),
        new(System.Windows.Media.Color.FromRgb(0x00, 0xB7, 0xE6)),
        new(System.Windows.Media.Color.FromRgb(0xF5, 0xB6, 0x42)),
        new(System.Windows.Media.Color.FromRgb(0x7E, 0xD9, 0x57))
    ];

    private static readonly string StatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SlayTheSpire2",
        "overlay",
        "state.json");

    private static readonly string ConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SlayTheSpire2Overlay",
        "config.json");

    private readonly DispatcherTimer _gameTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _stateTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly Forms.NotifyIcon _trayIcon;
    private OverlayConfig _config = OverlayConfig.CreateDefault();
    private nint _overlayWindow;
    private bool _isLoaded;
    private bool _hasGameplayMods;
    private bool _nativeStylesApplied;
    private bool _topmostApplied;
    private bool _isDraggingOverlay;
    private bool _hasManualPosition;
    private bool _isDragVisualReduced;
    private bool _hasOverlayDragMoved;
    private Visibility _menuVisibilityBeforeDrag = Visibility.Collapsed;
    private int _targetX;
    private int _targetY;
    private int _lastPinnedX = int.MinValue;
    private int _lastPinnedY = int.MinValue;
    private int _lastPinnedWidth = int.MinValue;
    private int _lastPinnedHeight = int.MinValue;
    private int _missingGameTicks;
    private System.Windows.Point _gearDragStartScreen;
    private double _gearDragStartLeft;
    private double _gearDragStartTop;
    private UIElement? _dragCaptureElement;
    private DateTime _lastTopmostRefreshUtc = DateTime.MinValue;
    private DateTime _lastStateWriteUtc = DateTime.MinValue;

    public MainWindow()
    {
        InitializeComponent();
        Width = OverlayWidth;
        Height = OverlayHeight;
        MinWidth = OverlayWidth;
        MinHeight = OverlayHeight;
        LoadConfig();
        RestoreManualPositionFromConfig();
        _hasGameplayMods = DetectOtherGameplayMods();
        ApplyConfigToUi();

        _trayIcon = CreateTrayIcon();
        _trayIcon.Visible = true;

        SourceInitialized += (_, _) => InitializeNativeWindow();
        Closing += (_, _) => _trayIcon.Dispose();

        _gameTimer.Tick += (_, _) => RefreshGameWindow();
        _stateTimer.Tick += (_, _) => RefreshState();
        _gameTimer.Start();
        _stateTimer.Start();

        RefreshGameWindow();
        RefreshState();
        _isLoaded = true;
    }

    private Forms.NotifyIcon CreateTrayIcon()
    {
        var contextMenu = new Forms.ContextMenuStrip();
        contextMenu.Items.Add("Show/hide menu", null, (_, _) => ToggleMenu());
        contextMenu.Items.Add("Exit", null, (_, _) => ShutdownOverlay());

        var icon = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "STS2 Overlay",
            ContextMenuStrip = contextMenu
        };
        icon.DoubleClick += (_, _) =>
        {
            Show();
            ToggleMenu();
            PinToTop();
        };
        return icon;
    }

    private void RefreshGameWindow()
    {
        if (!IsGameRunning())
        {
            HideOverlayAfterGracePeriod();
            return;
        }

        _missingGameTicks = 0;
        var shown = ShowOverlay();
        var moved = EnsureOverlayPosition();
        PinToTop(force: shown || moved);
        KeepOverlayAlwaysOnTop();
    }

    private bool IsGameRunning()
    {
        var gameProcess = Process.GetProcessesByName("SlayTheSpire2")
            .OrderByDescending(p => p.StartTime)
            .FirstOrDefault();
        return gameProcess is not null || NativeMethods.FindWindowByTitle("Slay the Spire 2") != nint.Zero;
    }

    private bool EnsureOverlayPosition()
    {
        if (_isDraggingOverlay)
        {
            return false;
        }

        if (!_hasManualPosition)
        {
            return AnchorOverlayToGameWindow();
        }

        return SetTargetPosition(
            ClampToVirtualScreenX(_targetX, GetOverlayWidth()),
            ClampToVirtualScreenY(_targetY, GetOverlayHeight()));
    }

    private bool AnchorOverlayToGameWindow()
    {
        var width = GetOverlayWidth();
        var height = GetOverlayHeight();
        var hwnd = NativeMethods.FindWindowByTitle("Slay the Spire 2");
        if (hwnd == nint.Zero ||
            !NativeMethods.TryGetWindowRect(hwnd, out var gameWindow) ||
            gameWindow.Width <= 0 ||
            gameWindow.Height <= 0)
        {
            return CenterOverlayOnScreen();
        }

        var gameTopLeft = DeviceToDip(new System.Windows.Point(gameWindow.Left, gameWindow.Top));
        var gameBottomRight = DeviceToDip(new System.Windows.Point(gameWindow.Right, gameWindow.Bottom));
        var x = (int)Math.Round(gameBottomRight.X - width - EdgePadding);
        var y = (int)Math.Round(gameTopLeft.Y + EdgePadding);
        return SetTargetPosition(
            ClampToVirtualScreenX(x, width),
            ClampToVirtualScreenY(y, height));
    }

    private bool CenterOverlayOnScreen()
    {
        var width = GetOverlayWidth();
        var height = GetOverlayHeight();
        var left = (int)Math.Floor(SystemParameters.VirtualScreenLeft);
        var top = (int)Math.Floor(SystemParameters.VirtualScreenTop);
        var screenWidth = (int)Math.Ceiling(SystemParameters.VirtualScreenWidth);
        var screenHeight = (int)Math.Ceiling(SystemParameters.VirtualScreenHeight);
        var x = left + Math.Max(0, (screenWidth - width) / 2);
        var y = top + Math.Max(0, (screenHeight - height) / 2);
        return SetTargetPosition(
            ClampToVirtualScreenX(x, width),
            ClampToVirtualScreenY(y, height));
    }

    private void PinToTop(bool force = false)
    {
        if (!IsVisible || _overlayWindow == nint.Zero)
        {
            return;
        }

        var width = GetOverlayWidth();
        var height = GetOverlayHeight();
        if (!force &&
            _topmostApplied &&
            _lastPinnedX == _targetX &&
            _lastPinnedY == _targetY &&
            _lastPinnedWidth == width &&
            _lastPinnedHeight == height)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _overlayWindow,
            NativeMethods.HwndTopMost,
            0,
            0,
            0,
            0,
            NativeMethods.SwpNoActivate |
            NativeMethods.SwpNoMove |
            NativeMethods.SwpNoSize |
            NativeMethods.SwpNoOwnerZOrder);
        Topmost = true;
        _topmostApplied = true;
        _lastPinnedX = _targetX;
        _lastPinnedY = _targetY;
        _lastPinnedWidth = width;
        _lastPinnedHeight = height;
        _lastTopmostRefreshUtc = DateTime.UtcNow;
    }

    private void KeepOverlayAlwaysOnTop()
    {
        if (!IsVisible || _overlayWindow == nint.Zero)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now - _lastTopmostRefreshUtc < TopmostRefreshInterval)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _overlayWindow,
            NativeMethods.HwndTopMost,
            0,
            0,
            0,
            0,
            NativeMethods.SwpNoActivate |
            NativeMethods.SwpNoMove |
            NativeMethods.SwpNoSize |
            NativeMethods.SwpNoOwnerZOrder);
        Topmost = true;
        _lastTopmostRefreshUtc = now;
    }

    private bool SetTargetPosition(int x, int y)
    {
        var changed = _targetX != x || _targetY != y || double.IsNaN(Left) || double.IsNaN(Top);
        _targetX = x;
        _targetY = y;
        if (double.IsNaN(Left) || Math.Abs(Left - x) > 0.5)
        {
            Left = x;
        }

        if (double.IsNaN(Top) || Math.Abs(Top - y) > 0.5)
        {
            Top = y;
        }

        return changed;
    }

    private System.Windows.Point DeviceToDip(System.Windows.Point point)
    {
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget is null
            ? point
            : source.CompositionTarget.TransformFromDevice.Transform(point);
    }

    private bool ShowOverlay()
    {
        var shown = false;
        if (!IsVisible)
        {
            Show();
            shown = true;
        }

        if (!_nativeStylesApplied)
        {
            ApplyExtendedWindowStyles();
        }

        return shown;
    }

    private void HideOverlay()
    {
        MenuPanel.Visibility = Visibility.Collapsed;
        if (!IsVisible)
        {
            return;
        }

        if (_overlayWindow != nint.Zero)
        {
            NativeMethods.ShowWindow(_overlayWindow, SwHide);
        }

        Hide();
        _topmostApplied = false;
    }

    private void HideOverlayAfterGracePeriod()
    {
        _missingGameTicks++;
        if (_missingGameTicks >= MissingGameHideTicks)
        {
            HideOverlay();
        }
    }

    private int GetOverlayWidth()
    {
        return Math.Max(260, (int)Math.Ceiling(OverlayWidth * _config.Scale));
    }

    private int GetOverlayHeight()
    {
        return Math.Max(190, (int)Math.Ceiling(OverlayHeight * _config.Scale));
    }

    private static int ClampToVirtualScreenX(int x, int width)
    {
        var left = (int)Math.Floor(SystemParameters.VirtualScreenLeft);
        var right = (int)Math.Ceiling(SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth);
        var min = left + 4;
        var max = right - width - 4;
        if (max < min)
        {
            return left + Math.Max(0, right - left - width) / 2;
        }

        return Math.Clamp(x, min, max);
    }

    private static int ClampToVirtualScreenY(int y, int height)
    {
        var top = (int)Math.Floor(SystemParameters.VirtualScreenTop);
        var bottom = (int)Math.Ceiling(SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight);
        var min = top + 4;
        var max = bottom - height - 4;
        if (max < min)
        {
            return top + Math.Max(0, bottom - top - height) / 2;
        }

        return Math.Clamp(y, min, max);
    }

    private void RefreshState()
    {
        if (!File.Exists(StatePath))
        {
            StatusText.Text = IsVisible ? "Waiting for data source" : "Waiting for game";
            ClearMetrics();
            return;
        }

        try
        {
            var info = new FileInfo(StatePath);
            if (info.LastWriteTimeUtc == _lastStateWriteUtc)
            {
                return;
            }

            _lastStateWriteUtc = info.LastWriteTimeUtc;
            var state = JsonSerializer.Deserialize<OverlayState>(File.ReadAllText(StatePath), _jsonOptions);
            if (state is not null)
            {
                UpdateMetrics(state);
            }
        }
        catch (IOException)
        {
        }
        catch (JsonException)
        {
            StatusText.Text = "Reading data source...";
        }
    }

    private void UpdateMetrics(OverlayState state)
    {
        var stale = DateTimeOffset.UtcNow - state.UpdatedAt > TimeSpan.FromSeconds(3);
        var status = state.InCombat
            ? stale ? "Combat data stale" : $"In combat | Floor {state.Floor}"
            : state.Status ?? "Waiting for combat";
        StatusText.Text = _hasGameplayMods ? status + " | gameplay mod detected" : status;

        DamageText.Text = $"Total damage {state.RunTotals?.DamageDealt ?? state.CombatTotals?.DamageDealt ?? 0}";
        TakenText.Text = $"Damage taken {state.RunTotals?.DamageTaken ?? state.CombatTotals?.DamageTaken ?? 0}";
        CardsText.Text = $"Cards played {state.CombatTotals?.CardsPlayed ?? 0}";
        TurnText.Text = $"Turn {state.Turn}";
        var budgetDamage = CalculateBudgetPlan(state.Hand, state.Player?.Energy ?? 0, c => c.Damage);
        var budgetBlock = CalculateBudgetPlan(state.Hand, state.Player?.Energy ?? 0, c => c.Block);
        BestDamageText.Text = $"费内伤害 {FormatPlan(budgetDamage)}";
        BestBlockText.Text = $"费内防御 {FormatPlan(budgetBlock)}";
        UpdatePlayerDamageBars(state);
    }

    private void UpdatePlayerDamageBars(OverlayState state)
    {
        PlayerDamageBarsPanel.Children.Clear();

        var players = state.PlayerTotals?.Take(4).ToList();
        if (players is null || players.Count == 0)
        {
            PlayerDamageBarsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var indexedPlayers = players
            .Select((player, index) => (Player: player, Index: index))
            .ToList();
        var playersWithDamage = indexedPlayers.Where(p => p.Player.DamageDealt > 0).ToList();
        var displayedPlayers = playersWithDamage.Count > 0 ? playersWithDamage : indexedPlayers;
        var totalDamage = Math.Max(0, displayedPlayers.Sum(p => p.Player.DamageDealt));

        for (var i = 0; i < displayedPlayers.Count; i++)
        {
            var (player, playerIndex) = displayedPlayers[i];
            var percent = totalDamage <= 0
                ? 0
                : Math.Clamp(player.DamageDealt * 100.0 / totalDamage, 0, 100);
            var displayName = string.IsNullOrWhiteSpace(player.DisplayName)
                ? $"Player {playerIndex + 1}"
                : player.DisplayName.Trim();

            PlayerDamageBarsPanel.Children.Add(CreatePlayerDamageBar(
                displayName,
                player.DamageDealt,
                percent,
                PlayerDamageBrushes[playerIndex % PlayerDamageBrushes.Length],
                i == 0));
        }

        PlayerDamageBarsPanel.Visibility = Visibility.Visible;
    }

    private static Border CreatePlayerDamageBar(string displayName, int damage, double percent, System.Windows.Media.Brush fillBrush, bool isFirst)
    {
        var track = new Border
        {
            Height = 16,
            Margin = new Thickness(0, isFirst ? 0 : 4, 0, 0),
            Background = PlayerDamageTrackBrush,
            BorderBrush = PlayerDamageBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(1),
            SnapsToDevicePixels = true
        };

        var grid = new Grid { ClipToBounds = true };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(percent, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - percent, GridUnitType.Star) });

        var fill = new Border
        {
            Background = fillBrush,
            Opacity = 0.95
        };
        Grid.SetColumn(fill, 0);
        grid.Children.Add(fill);

        var labelGrid = new Grid
        {
            Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = CreatePlayerDamageText(displayName);
        nameText.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(nameText, 0);
        labelGrid.Children.Add(nameText);

        var damageText = CreatePlayerDamageText(damage.ToString());
        damageText.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(damageText, 1);
        labelGrid.Children.Add(damageText);

        var percentText = CreatePlayerDamageText($"{Math.Round(percent)}%");
        percentText.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(percentText, 2);
        labelGrid.Children.Add(percentText);

        Grid.SetColumnSpan(labelGrid, 2);
        grid.Children.Add(labelGrid);
        track.Child = grid;
        return track;
    }

    private static TextBlock CreatePlayerDamageText(string text)
    {
        var textBlock = new TextBlock
        {
            Text = text,
            Foreground = PlayerDamageTextBrush,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        TextOptions.SetTextFormattingMode(textBlock, TextFormattingMode.Display);
        return textBlock;
    }

    private static string FormatBest(BestCard? card)
    {
        return card is null || card.Value <= 0 ? "-" : $"{card.Value} {card.Name}";
    }

    private static BudgetPlan CalculateBudgetPlan(List<HandCard>? hand, int energy, Func<HandCard, int> valueSelector)
    {
        if (hand is null || hand.Count == 0 || energy < 0)
        {
            return BudgetPlan.Empty;
        }

        var candidates = hand
            .Where(c => c.Playable && c.Cost <= energy && valueSelector(c) > 0)
            .Select(c => new BudgetCard(c.Name, Math.Max(0, c.Cost), valueSelector(c)))
            .ToList();
        if (candidates.Count == 0)
        {
            return BudgetPlan.Empty;
        }

        var plans = Enumerable.Range(0, energy + 1)
            .Select(_ => BudgetPlan.Empty)
            .ToArray();

        foreach (var card in candidates)
        {
            for (var cost = energy; cost >= card.Cost; cost--)
            {
                var previous = plans[cost - card.Cost];
                var next = previous.Add(card);
                if (next.IsBetterThan(plans[cost]))
                {
                    plans[cost] = next;
                }
            }
        }

        return plans.OrderByDescending(p => p.Value)
            .ThenBy(p => p.Cost)
            .ThenByDescending(p => p.Cards.Count)
            .First();
    }

    private static string FormatPlan(BudgetPlan plan)
    {
        return plan.Value <= 0 ? "-" : $"{plan.Value} ({string.Join("+", plan.Cards)})";
    }

    private static string FormatEnemies(List<EnemyState>? enemies)
    {
        if (enemies is null || enemies.Count == 0)
        {
            return "-";
        }

        return string.Join(" | ", enemies.Select(e => $"{e.Name} {e.CurrentHp}/{e.MaxHp} block {e.Block}"));
    }

    private static string FormatHand(List<HandCard>? hand)
    {
        if (hand is null || hand.Count == 0)
        {
            return "-";
        }

        return string.Join(" | ", hand.Select(c => $"{c.Name}[{c.Cost}] dmg {c.Damage} block {c.Block}"));
    }

    private void ClearMetrics()
    {
        DamageText.Text = string.Empty;
        TakenText.Text = string.Empty;
        CardsText.Text = string.Empty;
        TurnText.Text = string.Empty;
        BestDamageText.Text = string.Empty;
        BestBlockText.Text = string.Empty;
        PlayerDamageBarsPanel.Children.Clear();
        PlayerDamageBarsPanel.Visibility = Visibility.Collapsed;
    }

    private void ApplyConfigToUi()
    {
        OpacitySlider.Value = _config.Opacity;
        ScaleSlider.Value = _config.Scale;
        DataPanel.Opacity = _config.Opacity;
        RootScale.ScaleX = _config.Scale;
        RootScale.ScaleY = _config.Scale;
        ApplyOverlayWindowSize();
    }

    private void ApplyOverlayWindowSize()
    {
        Width = GetOverlayWidth();
        Height = GetOverlayHeight();
        MinWidth = Width;
        MinHeight = Height;
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var config = JsonSerializer.Deserialize<OverlayConfig>(File.ReadAllText(ConfigPath), _jsonOptions);
                if (config is not null)
                {
                    _config = config.Normalize();
                    SaveConfig();
                    return;
                }
            }
        }
        catch
        {
        }

        _config = OverlayConfig.CreateDefault();
        SaveConfig();
    }

    private void RestoreManualPositionFromConfig()
    {
        if (!_config.ManualX.HasValue || !_config.ManualY.HasValue)
        {
            return;
        }

        _targetX = ClampToVirtualScreenX(_config.ManualX.Value, GetOverlayWidth());
        _targetY = ClampToVirtualScreenY(_config.ManualY.Value, GetOverlayHeight());
        _hasManualPosition = true;
    }

    private static bool DetectOtherGameplayMods()
    {
        var gameDir = Environment.GetEnvironmentVariable("STS2_GAME_DIR");
        if (string.IsNullOrWhiteSpace(gameDir))
        {
            return false;
        }

        var modsPath = Path.Combine(gameDir, "mods");
        try
        {
            if (!Directory.Exists(modsPath))
            {
                return false;
            }

            foreach (var manifestPath in Directory.EnumerateFiles(modsPath, "*.json", SearchOption.AllDirectories))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var root = document.RootElement;
                var id = root.TryGetProperty("id", out var idElement) ? idElement.GetString() : "";
                var affectsGameplay = root.TryGetProperty("affects_gameplay", out var affectsElement) && affectsElement.ValueKind == JsonValueKind.True;
                if (affectsGameplay && !string.Equals(id, "Sts2OverlayExporter", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private void SaveConfig()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_config.Normalize(), _jsonOptions));
    }

    private void InitializeNativeWindow()
    {
        _overlayWindow = new WindowInteropHelper(this).Handle;
        ApplyExtendedWindowStyles();
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
        PinToTop();
    }

    private void ApplyExtendedWindowStyles()
    {
        if (_overlayWindow == nint.Zero)
        {
            return;
        }

        var exStyle = NativeMethods.GetWindowLongPtr(_overlayWindow, NativeMethods.GwlExStyle);
        exStyle = (exStyle | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate) & ~NativeMethods.WsExAppWindow;
        NativeMethods.SetWindowLongPtr(_overlayWindow, NativeMethods.GwlExStyle, exStyle);
        _nativeStylesApplied = true;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != NativeMethods.WmNcHitTest)
        {
            return nint.Zero;
        }

        var point = PointFromScreen(new System.Windows.Point(NativeMethods.GetXLParam(lParam), NativeMethods.GetYLParam(lParam)));
        if (!IsPointInteractive(GearButton, point) &&
            (MenuPanel.Visibility != Visibility.Visible || !IsPointInteractive(MenuPanel, point)))
        {
            handled = true;
            return NativeMethods.HtTransparent;
        }

        return nint.Zero;
    }

    private bool IsPointInteractive(FrameworkElement element, System.Windows.Point windowPoint)
    {
        if (!element.IsVisible)
        {
            return false;
        }

        var topLeft = element.TransformToAncestor(this).Transform(new System.Windows.Point(0, 0));
        var rect = new Rect(topLeft, new System.Windows.Size(element.ActualWidth, element.ActualHeight));
        return rect.Contains(windowPoint);
    }

    private void GearButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        BeginOverlayDrag((UIElement)sender);
    }

    private void GearButton_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ContinueOverlayDrag(e);
    }

    private void GearButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var moved = EndOverlayDrag();
        if (!moved)
        {
            ToggleMenu();
        }

        e.Handled = true;
    }

    private void DragSurface_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        BeginOverlayDrag((UIElement)sender);
    }

    private void DragSurface_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ContinueOverlayDrag(e);
    }

    private void DragSurface_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndOverlayDrag();
    }

    private void BeginOverlayDrag(UIElement source)
    {
        _gearDragStartScreen = DeviceToDip(NativeMethods.GetCursorScreenPoint());
        _gearDragStartLeft = double.IsNaN(Left) ? _targetX : Left;
        _gearDragStartTop = double.IsNaN(Top) ? _targetY : Top;
        _isDraggingOverlay = true;
        _isDragVisualReduced = false;
        _hasOverlayDragMoved = false;
        _dragCaptureElement = source;
        source.CaptureMouse();
    }

    private void ContinueOverlayDrag(System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingOverlay || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var currentScreen = DeviceToDip(NativeMethods.GetCursorScreenPoint());
        if (Math.Abs(currentScreen.X - _gearDragStartScreen.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(currentScreen.Y - _gearDragStartScreen.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _hasOverlayDragMoved = true;
        ReduceVisualsForDrag();
        var width = GetOverlayWidth();
        var height = GetOverlayHeight();
        SetTargetPosition(
            ClampToVirtualScreenX((int)Math.Round(_gearDragStartLeft + currentScreen.X - _gearDragStartScreen.X), width),
            ClampToVirtualScreenY((int)Math.Round(_gearDragStartTop + currentScreen.Y - _gearDragStartScreen.Y), height));
    }

    private bool EndOverlayDrag()
    {
        var moved = _isDraggingOverlay && _hasOverlayDragMoved;
        if (_isDraggingOverlay && _hasOverlayDragMoved)
        {
            SaveAbsolutePositionFromWindow();
            RestoreVisualsAfterDrag();
            PinToTop(force: true);
        }

        _isDraggingOverlay = false;
        _hasOverlayDragMoved = false;
        _dragCaptureElement?.ReleaseMouseCapture();
        _dragCaptureElement = null;
        return moved;
    }

    private void ReduceVisualsForDrag()
    {
        if (_isDragVisualReduced)
        {
            return;
        }

        _menuVisibilityBeforeDrag = MenuPanel.Visibility;
        MenuPanel.Visibility = Visibility.Collapsed;
        DataPanel.Visibility = Visibility.Hidden;
        _isDragVisualReduced = true;
    }

    private void RestoreVisualsAfterDrag()
    {
        if (!_isDragVisualReduced)
        {
            return;
        }

        DataPanel.Visibility = Visibility.Visible;
        MenuPanel.Visibility = _menuVisibilityBeforeDrag;
        _isDragVisualReduced = false;
    }

    private void ToggleMenu()
    {
        SyncTargetFromWindow();
        MenuPanel.Visibility = MenuPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        PinToTop(force: true);
    }

    private void SaveAbsolutePositionFromWindow()
    {
        SyncTargetFromWindow();
        _hasManualPosition = true;
        _config.ManualX = _targetX;
        _config.ManualY = _targetY;
        SaveConfig();
    }

    private void SyncTargetFromWindow()
    {
        if (!double.IsNaN(Left))
        {
            _targetX = (int)Math.Round(Left);
        }

        if (!double.IsNaN(Top))
        {
            _targetY = (int)Math.Round(Top);
        }

    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DataPanel is null)
        {
            return;
        }

        DataPanel.Opacity = e.NewValue;
        if (_isLoaded)
        {
            _config.Opacity = e.NewValue;
            SaveConfig();
        }
    }

    private void ScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (RootScale is null)
        {
            return;
        }

        RootScale.ScaleX = e.NewValue;
        RootScale.ScaleY = e.NewValue;
        if (_isLoaded)
        {
            _config.Scale = e.NewValue;
            ApplyOverlayWindowSize();
            SetTargetPosition(
                ClampToVirtualScreenX(_targetX, GetOverlayWidth()),
                ClampToVirtualScreenY(_targetY, GetOverlayHeight()));
            SaveConfig();
            PinToTop(force: true);
        }
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        _hasManualPosition = false;
        _config.ManualX = null;
        _config.ManualY = null;
        SaveConfig();
        AnchorOverlayToGameWindow();
        PinToTop(force: true);
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e) => ShutdownOverlay();

    private void ShutdownOverlay()
    {
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        System.Windows.Application.Current.Shutdown();
    }
}

public sealed class OverlayConfig
{
    public double Opacity { get; set; } = 0.86;
    public double Scale { get; set; } = 1.0;
    public int? ManualX { get; set; }
    public int? ManualY { get; set; }
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public int? OffsetX { get; set; }
    public int? OffsetY { get; set; }

    public static OverlayConfig CreateDefault()
    {
        return new OverlayConfig();
    }

    public OverlayConfig Normalize()
    {
        Opacity = Math.Clamp(Opacity, 0.35, 1.0);
        Scale = Math.Clamp(Scale, 0.75, 1.35);
        if ((!ManualX.HasValue || !ManualY.HasValue) && WindowX.HasValue && WindowY.HasValue)
        {
            ManualX = WindowX;
            ManualY = WindowY;
        }

        WindowX = null;
        WindowY = null;
        OffsetX = null;
        OffsetY = null;
        return this;
    }
}

public sealed class OverlayState
{
    public DateTimeOffset UpdatedAt { get; set; }
    public bool InCombat { get; set; }
    public string? Status { get; set; }
    public string RunKey { get; set; } = "";
    public int Floor { get; set; }
    public int Turn { get; set; }
    public PlayerState? Player { get; set; }
    public RunTotals? RunTotals { get; set; }
    public CombatTotals? CombatTotals { get; set; }
    public List<PlayerTotals>? PlayerTotals { get; set; }
    public BestCards? Best { get; set; }
    public List<EnemyState>? Enemies { get; set; }
    public List<HandCard>? Hand { get; set; }
}

public sealed class PlayerState
{
    public int CurrentHp { get; set; }
    public int MaxHp { get; set; }
    public int Block { get; set; }
    public int Energy { get; set; }
    public int MaxEnergy { get; set; }
}

public sealed class CombatTotals
{
    public int DamageDealt { get; set; }
    public int DamageTaken { get; set; }
    public int BlockGained { get; set; }
    public int CardsPlayed { get; set; }
}

public sealed class RunTotals
{
    public int DamageDealt { get; set; }
    public int DamageTaken { get; set; }
}

public sealed class PlayerTotals
{
    public ulong PlayerId { get; set; }
    public string DisplayName { get; set; } = "";
    public int DamageDealt { get; set; }
    public int DamageTaken { get; set; }
}

public sealed class BestCards
{
    public BestCard? Damage { get; set; }
    public BestCard? Block { get; set; }
}

public sealed class BestCard
{
    public string Name { get; set; } = "";
    public int Value { get; set; }
}

public sealed class EnemyState
{
    public string Name { get; set; } = "";
    public int CurrentHp { get; set; }
    public int MaxHp { get; set; }
    public int Block { get; set; }
}

public sealed class HandCard
{
    public string Name { get; set; } = "";
    public int Cost { get; set; }
    public int Damage { get; set; }
    public int Block { get; set; }
    public bool Playable { get; set; }
}

internal sealed record BudgetCard(string Name, int Cost, int Value);

internal sealed record BudgetPlan(int Value, int Cost, List<string> Cards)
{
    public static BudgetPlan Empty { get; } = new(0, 0, []);

    public BudgetPlan Add(BudgetCard card)
    {
        var cards = new List<string>(Cards) { card.Name };
        return new BudgetPlan(Value + card.Value, Cost + card.Cost, cards);
    }

    public bool IsBetterThan(BudgetPlan other)
    {
        if (Value != other.Value)
        {
            return Value > other.Value;
        }

        if (Cost != other.Cost)
        {
            return Cost < other.Cost;
        }

        return Cards.Count > other.Cards.Count;
    }
}

internal static class NativeMethods
{
    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    public const int WmNcHitTest = 0x0084;
    public const int GwlExStyle = -20;
    public const int SwpNoSize = 0x0001;
    public const int SwpNoMove = 0x0002;
    public const int SwpNoActivate = 0x0010;
    public const int SwpShowWindow = 0x0040;
    public const int SwpNoOwnerZOrder = 0x0200;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    public static readonly nint HtTransparent = new(-1);
    public static readonly nint HwndTopMost = new(-1);
    public static readonly nint WsExToolWindow = new(0x00000080);
    public static readonly nint WsExAppWindow = new(0x00040000);
    public static readonly nint WsExNoActivate = new(0x08000000);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
    private static extern nint FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    public static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static extern nint SetWindowLongPtr(nint hwnd, int index, nint newLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointNative point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out RectNative rect);

    public static int GetXLParam(nint lParam) => unchecked((short)(long)lParam);
    public static int GetYLParam(nint lParam) => unchecked((short)((long)lParam >> 16));

    public static nint FindWindowByTitle(string titlePart)
    {
        var exact = FindWindow(null, titlePart);
        if (exact != nint.Zero)
        {
            return exact;
        }

        nint result = nint.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            var title = new StringBuilder(256);
            GetWindowText(hwnd, title, title.Capacity);
            if (!title.ToString().Contains(titlePart, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            result = hwnd;
            return false;
        }, nint.Zero);
        return result;
    }

    public static System.Windows.Point GetCursorScreenPoint()
    {
        return GetCursorPos(out var point)
            ? new System.Windows.Point(point.X, point.Y)
            : new System.Windows.Point(0, 0);
    }

    public static RectNative GetVirtualScreenRect()
    {
        var left = GetSystemMetrics(SmXVirtualScreen);
        var top = GetSystemMetrics(SmYVirtualScreen);
        var width = GetSystemMetrics(SmCxVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);
        return new RectNative(left, top, left + width, top + height);
    }

    public static bool TryGetWindowRect(nint hwnd, out RectNative rect)
    {
        rect = default;
        return hwnd != nint.Zero && GetWindowRect(hwnd, out rect);
    }

}

[StructLayout(LayoutKind.Sequential)]
internal struct PointNative
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RectNative
{
    public RectNative(int left, int top, int right, int bottom)
    {
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}
