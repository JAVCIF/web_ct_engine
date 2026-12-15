using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WebCTEngine.Core;
using WebCTEngine.Core.Config;
using WebCTEngine.Core.Launch;

namespace WebCTEngine.App;

public partial class MainWindow : Window
{
    private const int MaxResultRows = 2000;
    private const int MaxLogRows = 5000;

    private readonly AppSettings _cfg;
    private readonly string? _launchId;
    private readonly ObservableCollection<GameRow> _games = [];
    private readonly ObservableCollection<ResultRow> _results = [];
    private readonly ObservableCollection<CheatRow> _cheats = [];
    private ICollectionView? _cheatsView;
    private readonly string? _openFile;
    private readonly ObservableCollection<VarRowVm> _vars = [];
    private readonly ObservableCollection<LogRow> _log = [];
    private readonly ObservableCollection<ActorRow> _actors = [];
    private readonly ObservableCollection<InvRow> _inv = [];
    private readonly ObservableCollection<DiffRowVm> _cmp = [];
    private ICollectionView? _invView, _cmpView;
    private readonly Dictionary<int, LogRow> _logByK = [];
    private readonly ICollectionView _varsView;
    private readonly ICollectionView _logView;
    private readonly DispatcherTimer _timer = new();

    private GameSession? _s;
    private GameEntry? _game;                       // juego de la sesión (puede ser temporal)
    private bool _gameIsTemp;
    private bool _busy, _editing, _scanActive, _initializing = true;
    private int _logSeq, _tick;
    private string _varKind = "";

    public MainWindow(string[] args)
    {
        _cfg = ConfigStore.Load();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--launch") _launchId = args[i + 1];
        _openFile = args.FirstOrDefault(a => a.EndsWith(TableFile.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(a));

        App.SetLanguage(string.IsNullOrEmpty(_cfg.Language) ? App.SystemLanguage : _cfg.Language);
        InitializeComponent();

        Width = Math.Max(MinWidth, _cfg.WindowWidth);
        Height = Math.Max(MinHeight, _cfg.WindowHeight);
        VersionText.Text = "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0");

        foreach (var g in _cfg.Games.OrderByDescending(g => g.LastPlayed)) _games.Add(NewGameRow(g));
        GamesGrid.ItemsSource = _games;
        ResultsGrid.ItemsSource = _results;
        _cheatsView = CollectionViewSource.GetDefaultView(_cheats);
        _cheatsView.Filter = o => o is CheatRow r && TableTree.IsVisible(r.Entry, _byId);
        CheatGrid.ItemsSource = _cheatsView;
        CheatGrid.ContextMenu = new ContextMenu();   // se llena al abrirse (CheatGrid_ContextMenuOpening)

        _varsView = CollectionViewSource.GetDefaultView(_vars);
        _varsView.Filter = VarFilterPredicate;
        VarsGrid.ItemsSource = _varsView;

        ActorsGrid.ItemsSource = _actors;
        _invView = CollectionViewSource.GetDefaultView(_inv);
        _invView.Filter = o => o is InvRow r && (InvOwned.IsChecked != true || r.Owned) &&
                               (InvFilter.Text.Trim().Length == 0 || r.Name.Contains(InvFilter.Text.Trim(), StringComparison.OrdinalIgnoreCase) ||
                                r.Id.ToString() == InvFilter.Text.Trim());
        InvGrid.ItemsSource = _invView;
        _cmpView = CollectionViewSource.GetDefaultView(_cmp);
        _cmpView.Filter = o => o is DiffRowVm r && (CmpFilter.Text.Trim().Length == 0 ||
                               r.Label.Contains(CmpFilter.Text.Trim(), StringComparison.OrdinalIgnoreCase) ||
                               r.PathText.Contains(CmpFilter.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        CmpGrid.ItemsSource = _cmpView;

        _logView = CollectionViewSource.GetDefaultView(_log);
        _logView.Filter = LogFilterPredicate;
        LogGrid.ItemsSource = _logView;

        LangBox.SelectedIndex = CurrentLang == "en" ? 1 : 0;
        LePath.Text = string.IsNullOrEmpty(_cfg.LeProcPath) ? ConfigStore.FindLeProc() ?? "" : _cfg.LeProcPath;
        BasePort.Text = _cfg.BasePort.ToString();
        RefreshMs.Text = _cfg.RefreshMs.ToString();

        BuildCombos();
        BuildConsoleTemplates();
        UpdateConnUi();
        ShowPage(0);

        _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_cfg.RefreshMs, 150, 5000));
        _timer.Tick += Timer_Tick;
        _timer.Start();

        SourceInitialized += (_, _) => DarkTitleBar();
        Loaded += OnLoaded;
        Closing += OnClosing;
        _initializing = false;
    }

    private int _page;
    private const int PageGames = 0, PageScanner = 1, PageTable = 2, PageVars = 3, PageParty = 4,
                      PageMonitor = 5, PageCompare = 6, PageConsole = 7, PageSettings = 8;

    private void ShowPage(int index)
    {
        _page = Math.Max(0, index);
        for (int i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == _page ? Visibility.Visible : Visibility.Collapsed;
    }

    private string CurrentLang => string.IsNullOrEmpty(_cfg.Language) ? App.SystemLanguage : _cfg.Language;

    // ================================================================== ventana

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void DarkTitleBar()
    {
        try
        {
            int on = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
        }
        catch { }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_openFile is not null) { await OpenTableFileAsync(_openFile); return; }
        if (_launchId is null) return;
        var g = _cfg.Games.FirstOrDefault(x => x.Id == _launchId);
        if (g is not null) await LaunchGameAsync(g);
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        _cfg.WindowWidth = Width;
        _cfg.WindowHeight = Height;
        SaveCfg();
        if (_s is not null) { try { await _s.DisposeAsync(); } catch { } }
    }

    private void SaveCfg()
    {
        try { ConfigStore.Save(_cfg); } catch (Exception ex) { Status(ex.Message); }
    }

    private void Status(string text) => StatusText.Text = $"{DateTime.Now:HH:mm:ss}  {text}";

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Pages is null) return;
        ShowPage(Nav.SelectedIndex);
        if (Nav.SelectedIndex == PageVars) _ = ReloadVarsAsync();
        if (Nav.SelectedIndex == PageParty) _ = RefreshPartyAsync(true);
    }

    // ================================================================== idioma y combos

    private void LangBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || LangBox.SelectedItem is not ComboBoxItem it) return;
        _cfg.Language = (string)it.Tag;
        App.SetLanguage(_cfg.Language);
        BuildCombos();
        BuildConsoleTemplates();
        UpdateConnUi();
        if (_s is not null) _ = _s.SetLanguageAsync(_cfg.Language);
        OpenGamesList.Items.Refresh();
        SaveCfg();
    }

    private void BuildCombos()
    {
        int t = Math.Max(0, ScanTypeBox.SelectedIndex), sc = Math.Max(0, ScanScopeBox.SelectedIndex);
        ScanTypeBox.ItemsSource = new[]
        {
            new Opt<ScanType>(Core.ScanType.Number, "S.Type.Number"),
            new Opt<ScanType>(Core.ScanType.Text, "S.Type.Text"),
            new Opt<ScanType>(Core.ScanType.Bool, "S.Type.Bool")
        };
        ScanTypeBox.SelectedIndex = t;
        ScanScopeBox.ItemsSource = new[]
        {
            new Opt<ScanScope>(Core.ScanScope.Game, "S.Scope.Game"),
            new Opt<ScanScope>(Core.ScanScope.All, "S.Scope.All")
        };
        ScanScopeBox.SelectedIndex = sc;
        BuildModes();
        BuildVarKinds();
    }

    private ScanType SelType => (ScanTypeBox.SelectedItem as Opt<ScanType>)?.Value ?? Core.ScanType.Number;
    private ScanMode SelMode => (ScanModeBox.SelectedItem as Opt<ScanMode>)?.Value ?? Core.ScanMode.Exact;

    private void BuildModes()
    {
        var prev = SelMode;
        var m = new List<ScanMode>();
        switch (SelType)
        {
            case Core.ScanType.Number:
                m.AddRange(_scanActive
                    ? new[] { Core.ScanMode.Exact, Core.ScanMode.Changed, Core.ScanMode.Unchanged, Core.ScanMode.Increased,
                              Core.ScanMode.Decreased, Core.ScanMode.IncreasedBy, Core.ScanMode.DecreasedBy,
                              Core.ScanMode.NotEqual, Core.ScanMode.Greater, Core.ScanMode.Less, Core.ScanMode.Between }
                    : new[] { Core.ScanMode.Exact, Core.ScanMode.Unknown, Core.ScanMode.Greater, Core.ScanMode.Less, Core.ScanMode.Between });
                break;
            case Core.ScanType.Text:
                m.AddRange(_scanActive
                    ? new[] { Core.ScanMode.Exact, Core.ScanMode.Contains, Core.ScanMode.Changed, Core.ScanMode.Unchanged }
                    : new[] { Core.ScanMode.Contains, Core.ScanMode.Exact });
                break;
            default:
                m.AddRange(_scanActive
                    ? new[] { Core.ScanMode.Exact, Core.ScanMode.Changed, Core.ScanMode.Unchanged }
                    : new[] { Core.ScanMode.Exact, Core.ScanMode.Unknown });
                break;
        }
        var items = m.Select(x => new Opt<ScanMode>(x, "S.Mode." + x)).ToList();
        ScanModeBox.ItemsSource = items;
        int idx = items.FindIndex(o => o.Value == prev);
        ScanModeBox.SelectedIndex = idx >= 0 ? idx : 0;
        UpdateValueInputs();
    }

    private void UpdateValueInputs()
    {
        var mode = SelMode;
        bool needs = mode is not (Core.ScanMode.Unknown or Core.ScanMode.Changed or Core.ScanMode.Unchanged
                                  or Core.ScanMode.Increased or Core.ScanMode.Decreased);
        ScanValue.IsEnabled = needs;
        var vis = mode == Core.ScanMode.Between ? Visibility.Visible : Visibility.Collapsed;
        ScanValue2.Visibility = vis;
        ScanAndLabel.Visibility = vis;
        ScanRounded.Visibility = SelType == Core.ScanType.Number ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScanType_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScanModeBox is null) return;
        BuildModes();
    }

    private void ScanMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScanValue is null) return;
        UpdateValueInputs();
    }

    private void BuildVarKinds()
    {
        var kinds = new List<Opt<string>>();
        if (_s?.Info.IsRpgMaker == true)
        {
            kinds.Add(new("var", "S.Vars.Variables"));
            kinds.Add(new("sw", "S.Vars.Switches"));
        }
        else if (_s?.Info.IsTyrano == true)
        {
            kinds.Add(new("f", "S.Vars.TyF"));
            kinds.Add(new("sf", "S.Vars.TySf"));
            kinds.Add(new("tf", "S.Vars.TyTf"));
        }
        else if (_s?.Info.IsSugarCube == true)
        {
            kinds.Add(new("v", "S.Vars.ScVars"));
            kinds.Add(new("t", "S.Vars.ScTemp"));
        }
        else if (_s?.Info.IsRenPy == true)
        {
            kinds.Add(new("store", "S.Vars.RpStore"));
            kinds.Add(new("persistent", "S.Vars.RpPersistent"));
        }
        string prev = _varKind;
        VarKind.ItemsSource = kinds;
        int idx = kinds.FindIndex(k => k.Value == prev);
        VarKind.SelectedIndex = kinds.Count == 0 ? -1 : Math.Max(0, idx);
        VarsEmpty.Text = _s is null ? Loc.T("S.Msg.NotConnected")
                       : kinds.Count == 0 ? Loc.T("S.Vars.NotAvailable") : "";
    }

    // ================================================================== conexión

    private void UpdateConnUi()
    {
        bool on = _s is { IsConnected: true };
        ConnDot.Fill = on ? new SolidColorBrush(Color.FromRgb(0x4C, 0xD9, 0x64)) : new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77));
        BtnDisconnect.IsEnabled = on;
        if (!on)
        {
            ConnTitle.Text = Loc.T("S.Conn.None");
            ConnSub.Text = Loc.T("S.Conn.NoneSub");
            return;
        }
        var i = _s!.Info;
        ConnTitle.Text = string.IsNullOrWhiteSpace(i.Title) ? (_game?.Name ?? "?") : i.Title;
        ConnSub.Text = $"{i.Engine} · {Loc.T("S.Conn.Port")} {_s.Port}" +
                       (i.IsRpgMaker && !i.InGame ? " · " + Loc.T("S.Conn.TitleScreen") : "") +
                       (_gameIsTemp ? " · " + Loc.T("S.Conn.TempTable") : "");
    }

    private bool _reconnectRefused;

    /// <summary>¿Es el mismo juego? Por .exe (NW.js/Electron), carpeta (Ren'Py/RGSS), archivo (HTML) o título.</summary>
    private static bool SameGameAs(GameInfo a, GameInfo b)
    {
        if (!string.IsNullOrEmpty(a.Exe) && !string.IsNullOrEmpty(b.Exe)) return SamePath(a.Exe, b.Exe);
        if (!string.IsNullOrEmpty(a.Dir) && !string.IsNullOrEmpty(b.Dir)) return SamePath(a.Dir, b.Dir);
        static string Page(string u) => u.Split('#', '?')[0];
        if (a.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && b.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return string.Equals(Page(a.Url), Page(b.Url), StringComparison.OrdinalIgnoreCase);
        return a.Title == b.Title;
    }

    private async Task ConnectAsync(int port, GameEntry? entry, bool reconnect = false, GameInfo? previous = null)
    {
        if (!reconnect) await DisconnectAsync(false);
        Status(Loc.F(reconnect ? "S.Msg.Reconnecting" : "S.Msg.Connecting", port));
        try
        {
            _s = await GameSession.ConnectAsync(port, CurrentLang);
        }
        catch (Exception ex)
        {
            _s = null;
            Status(Loc.F("S.Msg.ConnectFail", port, ex.Message));
            UpdateConnUi();
            return;
        }

        var session = _s;
        session.Disconnected += () => Dispatcher.InvokeAsync(async () => { if (_s == session) await OnLostAsync(session); });
        // El juego recargó (F5): el agente se reinyecta; volver a aplicar los scripts activos
        session.Reinjected += () => Dispatcher.InvokeAsync(async () =>
        {
            if (_s != session) return;
            // Agente nuevo: su monitor arranca apagado y su registro vuelve a contar desde 0
            _logSeq = 0; _logByK.Clear();
            if (WatchOn.IsChecked == true) await session.SetWatchAsync(true);
            await PushWatchPathsAsync();
            await ReapplyTableAsync(session, scripts: true);
            Status(Loc.T("S.Msg.Reapplied"));
        });

        if (reconnect)
        {
            // El puerto solo sirve para encontrar la conexión: antes de tocar nada, comprobar que es el mismo juego
            if (previous is not null && !SameGameAs(previous, session.Info))
            {
                _s = null;
                _reconnectRefused = true;
                try { await session.DisposeAsync(); } catch { }
                UpdateConnUi();
                Status(Loc.F("S.Msg.ReconnectOther", session.Info.Title, port, previous.Title));
                return;
            }
            // Mismo proceso/página: el agente sigue vivo (scripts aplicados). Si el juego se reinició
            // o la página se recargó, el agente es nuevo: se reaplica todo y el registro empieza de cero.
            bool sameInstance = previous is not null && !string.IsNullOrEmpty(previous.Instance) &&
                                previous.Instance == session.Info.Instance;
            if (!sameInstance) { _logSeq = 0; _logByK.Clear(); }
            await ReapplyTableAsync(session, scripts: !sameInstance);
            if (WatchOn.IsChecked == true) await session.SetWatchAsync(true);
            await PushWatchPathsAsync();
            UpdateConnUi();
            Status(Loc.T("S.Msg.Reconnected"));
            return;
        }

        // ¿El juego conectado es de verdad el que se pidió? (por la ruta del .exe si el juego la expone)
        string? exe = session.Info.Exe;
        if (entry is not null && !string.IsNullOrEmpty(exe) && !SamePath(entry.ExePath, exe))
        {
            Status(Loc.F("S.Msg.OtherGame", session.Info.Title, entry.Name));
            entry = null;
        }
        _game = entry ?? MatchGame(session.Info);
        _gameIsTemp = _game is null;
        _game ??= new GameEntry { Name = session.Info.Title };
        if (!_gameIsTemp)
        {
            _game.LastPlayed = DateTime.Now;
            _games.FirstOrDefault(r => r.Entry == _game)?.Touch();
            SaveCfg();
        }

        LoadCheatTable();
        await ReapplyTableAsync(session, scripts: true);
        BuildConsoleTemplates();

        _scanActive = false;
        _results.Clear();
        BtnNextScan.IsEnabled = BtnResetScan.IsEnabled = false;
        ScanStatus.Text = "";
        BuildModes();

        _log.Clear(); _logByK.Clear(); _logSeq = 0;
        _tick = 0;
        if (WatchOn.IsChecked == true) await session.SetWatchAsync(true);

        await PushWatchPathsAsync();
        _actors.Clear(); _inv.Clear(); _cmp.Clear(); CmpStatus.Text = "";
        BuildVarKinds();
        await ReloadVarsAsync();
        UpdateConnUi();
        Status(Loc.F("S.Msg.Connected", session.Info.Title, session.Info.Engine));
    }

    private GameEntry? MatchGame(GameInfo info)
    {
        if (!string.IsNullOrEmpty(info.Exe))
            return _cfg.Games.FirstOrDefault(g => SamePath(g.ExePath, info.Exe));   // con exe: solo por ruta
        return _cfg.Games.FirstOrDefault(g => string.Equals(g.Name, info.Title, StringComparison.OrdinalIgnoreCase));
    }

    private async Task DisconnectAsync(bool message)
    {
        var s = _s;
        _s = null;
        if (s is not null) { try { await s.DisposeAsync(); } catch { } }
        _vars.Clear();
        UpdateConnUi();
        BuildVarKinds();
        if (message) Status(Loc.T("S.Msg.Disconnected"));
    }

    private async Task OnLostAsync(GameSession lost)
    {
        int port = lost.Port;
        var previous = lost.Info;
        _reconnectRefused = false;
        _s = null;
        UpdateConnUi();
        try { await lost.DisposeAsync(); } catch { }

        // Si el juego sigue respondiendo en el puerto, reconectar solo
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            if (_s is not null) return;                       // el usuario ya se conectó a otro
            if (await GameLauncher.ProbeAnyAsync(port) is not null)
            {
                await ConnectAsync(port, _game, reconnect: true, previous: previous);
                if (_s is not null || _reconnectRefused) return;   // reconectado, o el puerto es de otro juego
            }
            await Task.Delay(800 * attempt);
        }
        BuildVarKinds();
        Status(Loc.T("S.Msg.Lost"));
    }

    private async void BtnDisconnect_Click(object sender, RoutedEventArgs e) => await DisconnectAsync(true);

    /// <summary>Entre los juegos abiertos con depuración, busca el que corresponde a este .exe.</summary>
    private async Task<int?> FindPortOfGameAsync(List<OpenGame> open, GameEntry g)
    {
        foreach (var og in open)
        {
            var id = await GameSession.IdentifyAsync(og.Port);
            if (id is null) continue;
            bool? same = id.SameExe(g.ExePath);
            if (same == true) return og.Port;
            if (same == false) continue;
            // El juego no expone su .exe (p. ej. Electron): confirmar por título
            if (MessageBox.Show(this, Loc.F("S.Msg.ConfirmSameGame", id.Title, og.Port, g.Name), "Web CT Engine",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                return og.Port;
        }
        return null;
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    private async void BtnFindOpen_Click(object sender, RoutedEventArgs e)
    {
        Status(Loc.T("S.Msg.Scanning"));
        var found = await GameLauncher.ScanOpenGamesAsync(_cfg.BasePort, 30);
        OpenGamesList.ItemsSource = found.Select(f => new OpenGameItem(f)).ToList();
        Status(Loc.F("S.Msg.FoundOpen", found.Count));
        if (sender == BtnQuickConnect)
        {
            if (found.Count == 1) await ConnectAsync(found[0].Port, null);
            else Nav.SelectedIndex = 0;
        }
    }

    private async void BtnConnectOpen_Click(object sender, RoutedEventArgs e)
    {
        if (OpenGamesList.SelectedItem is not OpenGameItem it)
        {
            if (OpenGamesList.Items.Count == 1) it = (OpenGameItem)OpenGamesList.Items[0];
            else return;
        }
        await ConnectAsync(it.Game.Port, null);
    }

    // ================================================================== juegos

    private GameRow NewGameRow(GameEntry g)
    {
        var r = new GameRow(g);
        r.Changed += _ => SaveCfg();
        return r;
    }

    private GameRow? SelectedGame => GamesGrid.SelectedItem as GameRow;

    private static string? ExeInFolder(string dir)
    {
        foreach (var n in new[] { "Game.exe", "nw.exe", "game.exe" })
            if (File.Exists(Path.Combine(dir, n))) return Path.Combine(dir, n);
        var skip = new[] { "notification_helper", "crashpad", "unins", "setup", "config", "uninstall", "-32" };
        return Directory.EnumerateFiles(dir, "*.exe")
                   .FirstOrDefault(f => !skip.Any(s => Path.GetFileName(f).Contains(s, StringComparison.OrdinalIgnoreCase)))
               ?? Directory.EnumerateFiles(dir, "*.html").FirstOrDefault();
    }

    private GameEntry? AddGame(string path, bool quiet = false)
    {
        if (Directory.Exists(path)) path = ExeInFolder(path) ?? "";
        bool okExt = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                     path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
        if (!File.Exists(path) || !okExt)
        {
            Status(Loc.T("S.Msg.NoExe"));
            return null;
        }
        var existing = _games.FirstOrDefault(r => string.Equals(r.ExePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) { GamesGrid.SelectedItem = existing; return existing.Entry; }

        var det = GameDetector.Detect(path);
        if (!det.Supported && !quiet)
        {
            var msg = det.LooksPacked ? Loc.T("S.Msg.Packed") : Loc.T("S.Msg.UnknownEngine");
            if (MessageBox.Show(this, msg, "Web CT Engine", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return null;
        }
        var g = new GameEntry { Name = det.Title, ExePath = Path.GetFullPath(path), Kind = det.KindText };
        _cfg.Games.Add(g);
        var row = NewGameRow(g);
        _games.Insert(0, row);
        GamesGrid.SelectedItem = row;
        SaveCfg();
        Status(Loc.F("S.Msg.Added", g.Name, g.Kind));
        return g;
    }

    private void BtnAddGame_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = Loc.T("S.Dlg.ExeFilter"), Title = Loc.T("S.Games.Add") };
        if (d.ShowDialog(this) == true) AddGame(d.FileName);
    }

    private void GamesGrid_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void GamesGrid_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var f in files) AddGame(f);
    }

    private void GamesGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.InvokeAsync(SaveCfg, DispatcherPriority.Background);

    private async void GamesGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridCell>(d) is { Column.IsReadOnly: false }) return;
        if (SelectedGame is { } r) await LaunchGameAsync(r.Entry);
    }

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is { } r) await LaunchGameAsync(r.Entry);
        else Status(Loc.T("S.Msg.SelectGame"));
    }

    private async Task LaunchGameAsync(GameEntry g)
    {
        if (!File.Exists(g.ExePath)) { Status(Loc.T("S.Msg.NoExe")); return; }

        var running = GameLauncher.RunningInstances(g.ExePath);
        if (running.Count > 0)
        {
            // ¿Ya está abierto con conexión (acceso directo / modo compatibilidad)?
            var open = await GameLauncher.ScanOpenGamesAsync(_cfg.BasePort, 30);
            int? port = await FindPortOfGameAsync(open, g);
            if (port is not null)
            {
                foreach (var p in running) p.Dispose();
                await ConnectAsync(port.Value, g);
                return;
            }
            var ans = MessageBox.Show(this, Loc.F("S.Msg.RunningNoPort", g.Name), "Web CT Engine",
                                      MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) { foreach (var p in running) p.Dispose(); return; }
            Status(Loc.T("S.Msg.Closing"));
            await GameLauncher.CloseAsync(running, TimeSpan.FromSeconds(6));
            await Task.Delay(500);
        }

        Status(Loc.F("S.Msg.Launching", g.Name));
        try
        {
            int port = await GameLauncher.LaunchAsync(g.ExePath, g.UseLocaleEmulator, _cfg.LeProcPath, _cfg.BasePort);
            await ConnectAsync(port, g);
        }
        catch (PortBusyException pb)
        {
            Status(Loc.F("S.Msg.PortBusy", pb.Port));
            MessageBox.Show(this, Loc.F("S.Msg.PortBusy", pb.Port), "Web CT Engine", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (FileNotFoundException fnf) when (fnf.Message == "browser")
        {
            Status(Loc.T("S.Msg.NoBrowser"));
        }
        catch (TimeoutException)
        {
            Status(Loc.T("S.Msg.NoPort"));
            MessageBox.Show(this, Loc.T("S.Msg.NoPortLong"), "Web CT Engine", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Status(ex.Message);
        }
    }

    private void BtnRemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } r) return;
        if (MessageBox.Show(this, Loc.F("S.Msg.ConfirmRemove", r.Name), "Web CT Engine",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _cfg.Games.Remove(r.Entry);
        _games.Remove(r);
        SaveCfg();
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is { } r && File.Exists(r.ExePath))
            Process.Start("explorer.exe", $"/select,\"{r.ExePath}\"");
    }

    private void BtnShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } r) { Status(Loc.T("S.Msg.SelectGame")); return; }
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string safe = string.Concat(r.Name.Split(Path.GetInvalidFileNameChars()));
            string lnk = Path.Combine(desktop, $"{safe} (Web CT).lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell");
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = Environment.ProcessPath;
            sc.Arguments = $"--launch {r.Entry.Id}";
            sc.WorkingDirectory = Path.GetDirectoryName(r.ExePath);
            sc.IconLocation = r.ExePath + ",0";
            sc.Description = "Web CT Engine — " + r.Name;
            sc.Save();
            Status(Loc.F("S.Msg.ShortcutDone", lnk));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    // ================================================================== escáner

    private ScanArgs CurrentScanArgs() => new()
    {
        Type = SelType,
        Mode = SelMode,
        Scope = (ScanScopeBox.SelectedItem as Opt<ScanScope>)?.Value ?? Core.ScanScope.Game,
        Value = ScanValue.Text.Trim(),
        Value2 = ScanValue2.Text.Trim(),
        Rounded = ScanRounded.IsChecked == true
    };

    private bool CheckConnected()
    {
        if (_s is { IsConnected: true }) return true;
        Status(Loc.T("S.Msg.NotConnected"));
        return false;
    }

    private async Task RunScanAsync(bool first)
    {
        if (!CheckConnected()) return;
        var a = CurrentScanArgs();
        if (ScanValue.IsEnabled && a.Value.Length == 0) { ScanStatus.Text = Loc.T("S.Scan.NeedValue"); return; }

        BtnFirstScan.IsEnabled = BtnNextScan.IsEnabled = BtnResetScan.IsEnabled = false;
        ScanStatus.Text = Loc.T("S.Scan.Busy");
        try
        {
            var sum = first ? await _s!.FirstScanAsync(a) : await _s!.NextScanAsync(a);
            if (first) { _scanActive = true; BuildModes(); }
            await LoadResultsAsync();
            ScanStatus.Text = Loc.F("S.Scan.Done", sum.Count, sum.Ms) +
                              (sum.Truncated ? "  " + Loc.T("S.Scan.Truncated") : "") +
                              (sum.Count > MaxResultRows ? "  " + Loc.F("S.Scan.Showing", MaxResultRows) : "");
        }
        catch (ScanValueException sv) { ScanStatus.Text = Loc.F("S.Scan.BadValue", sv.Field); }
        catch (Exception ex) { ScanStatus.Text = ex.Message; }
        finally
        {
            BtnFirstScan.IsEnabled = true;
            BtnNextScan.IsEnabled = BtnResetScan.IsEnabled = _scanActive;
        }
    }

    private async Task LoadResultsAsync()
    {
        var page = await _s!.ResultsAsync(0, MaxResultRows);
        _results.Clear();
        foreach (var r in page.Rows)
            _results.Add(new ResultRow
            {
                Path = r.Path,
                Label = string.IsNullOrEmpty(r.Label) ? r.PathText : r.Label,
                PathText = r.PathText,
                Previous = Loc.Fmt(r.Previous),
                Value = Loc.Fmt(r.Value)
            });
    }

    private async void BtnFirstScan_Click(object sender, RoutedEventArgs e) => await RunScanAsync(true);
    private async void BtnNextScan_Click(object sender, RoutedEventArgs e) => await RunScanAsync(false);

    private async void BtnResetScan_Click(object sender, RoutedEventArgs e)
    {
        if (_s is not null) { try { await _s.ResetScanAsync(); } catch { } }
        _scanActive = false;
        _results.Clear();
        ScanStatus.Text = "";
        BtnNextScan.IsEnabled = BtnResetScan.IsEnabled = false;
        BuildModes();
    }

    private async void ScanValue_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        await RunScanAsync(!_scanActive);
    }

    private void BtnAddResults_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in ResultsGrid.SelectedItems.OfType<ResultRow>().ToList()) AddCheat(r.Path, r.Label, r.PathText);
    }

    private void ResultsGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is ResultRow r) AddCheat(r.Path, r.Label, r.PathText);
    }

    // ================================================================== tabla de trucos

    private List<CheatEntry> Table => _game?.Table ?? [];
    private Dictionary<string, CheatEntry> _byId = new();
    private IEnumerable<CheatRow> ValueRows => _cheats.Where(r => r.IsValue);

    private void LoadCheatTable() => RebuildCheatRows();

    /// <summary>Reconstruye las filas en orden de árbol (grupo → hijos) desde la tabla del juego.</summary>
    private void RebuildCheatRows()
    {
        // Conserva los valores ya leídos: así no quedan en blanco hasta la siguiente lectura
        var prev = new Dictionary<string, string>();
        foreach (var r in _cheats) if (r.IsValue) prev[r.Entry.Id] = r.Value;
        _cheats.Clear();
        if (_game is null) { _byId = new(); return; }
        _game.Table.RemoveAll(c => c.IsValue && !GamePath.TryCreate(c.PathJson, out _));
        foreach (var c in _game.Table)
            if (c.IsValue && GamePath.TryCreate(c.PathJson, out var gp)) c.PathJson = gp.Json;
        var ordered = TableTree.Ordered(_game.Table);
        _game.Table.Clear();
        _game.Table.AddRange(ordered);
        _byId = ordered.ToDictionary(e => e.Id);
        foreach (var c in ordered)
        {
            var row = NewCheatRow(c, TableTree.Depth(c, _byId));
            if (c.IsValue && prev.TryGetValue(c.Id, out var v)) row.Update(v, c.Frozen);
            _cheats.Add(row);
        }
        _cheatsView?.Refresh();
        _ = RefreshTableValuesAsync();   // las filas nuevas se leen ya, sin esperar al temporizador
    }

    /// <summary>Lee del juego los valores de las filas de la tabla.</summary>
    private readonly Dictionary<string, DateTime> _refreezeAt = new();

    /// <summary>
    /// Lee del juego los valores de las filas de la tabla. La casilla es lo que el usuario quiere:
    /// si el juego «reclama» una variable congelada (reinicio, volver al título, F5, objeto nuevo…),
    /// la fila sigue marcada y Web CT la vuelve a congelar con su valor, en vez de desmarcarla.
    /// </summary>
    private async Task RefreshTableValuesAsync(bool updateValues = true)
    {
        if (_s is not { IsConnected: true } s || _editing) return;
        var rows = ValueRows.ToList();
        if (!updateValues) rows = rows.Where(r => r.Entry.Frozen).ToList();
        if (rows.Count == 0) return;
        try
        {
            var rr = await s.ReadAsync(rows.Select(r => r.Path).ToList());
            var retry = new List<CheatRow>();
            for (int i = 0; i < rows.Count && i < rr.Count; i++)
            {
                var row = rows[i];
                bool locked = rr[i].Locked;
                if (row.Entry.Frozen && !locked)
                {
                    retry.Add(row);
                    locked = true;   // se mantiene marcada mientras se vuelve a congelar
                }
                if (updateValues) row.Update(rr[i].Exists ? Loc.Fmt(rr[i].Value) : "?", locked);
            }
            var now = DateTime.UtcNow;
            foreach (var row in retry)
            {
                // Como mucho un intento por segundo por fila (si la ruta aún no existe, falla y se reintenta)
                if (_refreezeAt.TryGetValue(row.Entry.Id, out var at) && now < at) continue;
                _refreezeAt[row.Entry.Id] = now.AddSeconds(1);
                try { await s.FreezeAsync(row.Path, row.Entry.FrozenValue); } catch { }
            }
        }
        catch { /* el temporizador lo vuelve a intentar */ }
    }

    private static string ScriptInfo(CheatEntry c) =>
        ScriptSections.Parse(c.Code ?? "").Toggle ? Loc.T("S.Table.ScriptToggle") : Loc.T("S.Table.ScriptOnce");

    private CheatRow NewCheatRow(CheatEntry c, int depth)
    {
        var row = new CheatRow
        {
            Entry = c, Depth = depth,
            Path = c.IsValue ? new GamePath(c.PathJson) : new GamePath("[]"),
            PathText = c.IsValue ? PathToText(c.PathJson) : c.IsScript ? ScriptInfo(c) : ""
        };
        row.Update("", c.IsValue ? c.Frozen : c.Active);
        row.ValueEdited += async r => { if (((CheatRow)r).IsValue) await WriteRowAsync(r); };
        row.FrozenToggled += async r => await OnCheatToggledAsync((CheatRow)r);
        row.DescriptionEdited += _ => SaveTable();
        return row;
    }

    private void EnsureTableOwner()
    {
        if (_game is null) { _game = new GameEntry { Name = "?" }; _gameIsTemp = true; }
    }

    private void AddCheat(GamePath path, string label, string pathText)
    {
        EnsureTableOwner();
        if (!GamePath.TryCreate(path.Json, out var safe)) { Status(Loc.T("S.Msg.BadPath")); return; }
        if (_game!.Table.Any(c => c.IsValue && c.PathJson == safe.Json)) { Status(Loc.T("S.Msg.AlreadyInTable")); return; }
        var entry = new CheatEntry { Description = string.IsNullOrWhiteSpace(label) ? pathText : label, PathJson = safe.Json };
        _game.Table.Add(entry);
        RebuildCheatRows();
        SaveTable();
        Status(Loc.F("S.Msg.AddedToTable", entry.Description));
    }

    private void SaveTable()
    {
        if (!_gameIsTemp) SaveCfg();
        _ = PushWatchPathsAsync();
    }

    /// <summary>El monitor vigila también las rutas de la tabla de trucos (para cualquier motor).</summary>
    private async Task PushWatchPathsAsync()
    {
        if (_s is not { IsConnected: true } s) return;
        try { await s.SetWatchPathsAsync(ValueRows.Select(c => c.Path).ToList()); } catch { }
    }

    private async Task WriteRowAsync(EditableRow r)
    {
        if (!CheckConnected()) return;
        try
        {
            bool ok = await _s!.WriteAsync(r.Path, r.Value);
            if (ok && r is CheatRow c && c.Frozen) { c.Entry.FrozenValue = r.Value; SaveTable(); }
            Status(ok ? Loc.T("S.Msg.Written") : Loc.T("S.Msg.WriteFail"));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    private async Task FreezeRowAsync(EditableRow r)
    {
        if (!CheckConnected()) { r.Update(r.Value, !r.Frozen); return; }
        try
        {
            if (r.Frozen)
            {
                bool ok = await _s!.FreezeAsync(r.Path);
                if (!ok) { r.Update(r.Value, false); Status(Loc.T("S.Msg.FreezeFail")); return; }
                if (r is CheatRow c) c.Entry.FrozenValue = r.Value;
                Status(Loc.T("S.Msg.Frozen"));
            }
            else
            {
                await _s!.UnfreezeAsync(r.Path);
                Status(Loc.T("S.Msg.Unfrozen"));
            }
            SaveTable();
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    /// <summary>La casilla de una fila: congela un valor, activa un script o un grupo.</summary>
    private async Task OnCheatToggledAsync(CheatRow r)
    {
        if (r.IsValue) await FreezeRowAsync(r);
        else if (r.IsScript) await RunScriptAsync(r, r.Frozen);
        else await GroupToggledAsync(r);
    }

    private static string ShortResult(string s)
    {
        s = s.Replace("\r", "").Replace("\n", " ").Trim();
        return s.Length > 120 ? s[..120] + "…" : s;
    }

    private async Task RunScriptAsync(CheatRow r, bool enable)
    {
        var sec = ScriptSections.Parse(r.Entry.Code ?? "");
        if (!sec.Toggle && !enable) { SaveTable(); return; }          // desmarcar uno de un solo uso: nada que hacer
        if (!CheckConnected()) { if (enable) r.Update(r.Value, false); SaveTable(); return; }
        string code = enable ? sec.Enable : sec.Disable;
        string res = string.IsNullOrWhiteSpace(code) ? "" : await _s!.EvalAsync(code);
        if (ScriptSections.IsError(res))
        {
            if (enable) r.Update(r.Value, false);
            Status(Loc.F("S.Msg.ScriptError", r.Description, ShortResult(res)));
        }
        else if (!sec.Toggle)
        {
            r.Update(r.Value, false);                                   // de un solo uso: vuelve a desmarcarse
            Status(Loc.F("S.Msg.ScriptRan", r.Description, ShortResult(res)));
        }
        else Status(Loc.F(enable ? "S.Msg.ScriptOn" : "S.Msg.ScriptOff", r.Description));
        SaveTable();
    }

    private async Task GroupToggledAsync(CheatRow g)
    {
        _cheatsView?.Refresh();
        if (g.Entry.ActivateChildren)
        {
            foreach (var child in _cheats.Where(c => c.Entry.ParentId == g.Entry.Id).ToList())
                if (child.Frozen != g.Frozen)
                {
                    child.Frozen = g.Frozen;   // dispara su propia acción (congelar, script, subgrupo)
                    await Task.Delay(10);
                }
        }
        SaveTable();
    }

    /// <summary>Al conectar (o si el juego recargó): reaplicar congelados y scripts activos.</summary>
    private async Task ReapplyTableAsync(GameSession session, bool scripts)
    {
        foreach (var row in ValueRows.Where(r => r.Frozen).ToList())
            await session.FreezeAsync(row.Path, row.Entry.FrozenValue);
        if (!scripts) return;
        foreach (var row in _cheats.Where(r => r.IsScript && r.Frozen).ToList())
        {
            var sec = ScriptSections.Parse(row.Entry.Code ?? "");
            if (!sec.Toggle || string.IsNullOrWhiteSpace(sec.Enable)) continue;
            var res = await session.EvalAsync(sec.Enable);
            if (ScriptSections.IsError(res)) Status(Loc.F("S.Msg.ScriptError", row.Description, ShortResult(res)));
        }
    }

    private void GroupArrow_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CheatRow { IsGroup: true } r }) return;
        e.Handled = true;
        r.Entry.Collapsed = !r.Entry.Collapsed;
        r.RefreshArrow();
        _cheatsView?.Refresh();
        SaveTable();
    }

    private void CheatGrid_BeginningEdit(object? sender, DataGridBeginningEditEventArgs e)
    {
        // Valor: solo en filas de valor. Scripts: doble clic abre el editor.
        if (e.Row.Item is CheatRow r && e.Column == CheatValueColumn && !r.IsValue) { e.Cancel = true; return; }
        _editing = true;
    }

    private async void CheatGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridCell>(d) is { } cell &&
            cell.Column == CheatValueColumn && cell.DataContext is CheatRow { IsScript: true } r)
            await EditScriptAsync(r);
    }

    private CheatRow? SelectedCheat => CheatGrid.SelectedItem as CheatRow;

    /// <summary>Grupo donde se insertan cosas nuevas: el seleccionado o el grupo de la fila seleccionada.</summary>
    private string? TargetParentId() =>
        SelectedCheat is { } r ? (r.IsGroup ? r.Entry.Id : r.Entry.ParentId) : null;

    private void BtnNewGroup_Click(object sender, RoutedEventArgs e) => NewGroup();

    private void NewGroup()
    {
        EnsureTableOwner();
        int n = _game!.Table.Count(c => c.IsGroup) + 1;
        var g = new CheatEntry { Kind = CheatKind.Group, Description = Loc.F("S.Table.GroupName", n), ParentId = TargetParentId() };
        _game.Table.Add(g);
        RebuildCheatRows();
        SaveTable();
        SelectEntry(g, rename: true);
    }

    private async void BtnNewScript_Click(object sender, RoutedEventArgs e) => await NewScriptAsync("", "");

    private async Task NewScriptAsync(string name, string code)
    {
        var ed = OpenEditor(name, code);
        if (ed.ShowDialog() != true) return;
        EnsureTableOwner();
        var entry = new CheatEntry { Kind = CheatKind.Script, Description = ed.ScriptName, Code = ed.Code, ParentId = TargetParentId() };
        _game!.Table.Add(entry);
        RebuildCheatRows();
        SaveTable();
        SelectEntry(entry);
        Nav.SelectedIndex = PageTable;
        Status(Loc.F("S.Msg.AddedToTable", entry.Description));
        await Task.CompletedTask;
    }

    private async Task EditScriptAsync(CheatRow r)
    {
        var ed = OpenEditor(r.Entry.Description, r.Entry.Code ?? "");
        if (ed.ShowDialog() != true) return;
        bool wasOn = r.Frozen && ScriptSections.Parse(r.Entry.Code ?? "").Toggle;
        if (wasOn) await RunScriptAsync(r, false);                     // apaga la versión vieja
        r.Entry.Description = ed.ScriptName;
        r.Entry.Code = ed.Code;
        RebuildCheatRows();
        SaveTable();
        if (wasOn && _cheats.FirstOrDefault(x => x.Entry == r.Entry) is { } nr) nr.Frozen = true;   // y enciende la nueva
    }

    private ScriptEditorWindow OpenEditor(string name, string code)
    {
        Func<string, Task<string>>? run = _s is { IsConnected: true } s ? c => s.EvalAsync(c) : null;
        return new ScriptEditorWindow(name, code, ScriptTemplates.EngineOf(_s?.Info), CurrentLang, run) { Owner = this };
    }

    private void SelectEntry(CheatEntry entry, bool rename = false)
    {
        var row = _cheats.FirstOrDefault(r => r.Entry == entry);
        if (row is null) return;
        CheatGrid.SelectedItem = row;
        CheatGrid.ScrollIntoView(row);
        if (rename)
        {
            CheatGrid.CurrentCell = new DataGridCellInfo(row, CheatDescColumn);
            CheatGrid.BeginEdit();
        }
    }

    // ---------------------------------------------------------------- menú contextual

    private void CheatGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = CheatGrid.ContextMenu ?? new ContextMenu();
        menu.Items.Clear();
        MenuItem Item(string key, Action act, bool enabled = true)
        {
            var mi = new MenuItem { Header = Loc.T(key), IsEnabled = enabled };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
            return mi;
        }
        var sel = CheatGrid.SelectedItems.OfType<CheatRow>().ToList();
        var one = sel.Count == 1 ? sel[0] : null;

        Item("S.Table.NewGroup", NewGroup);
        Item("S.Table.NewScript", () => _ = NewScriptAsync("", ""));
        if (one is { IsScript: true }) Item("S.Table.EditScript", () => _ = EditScriptAsync(one));
        if (one is not null) Item("S.Table.Rename", () => SelectEntry(one.Entry, rename: true));

        if (sel.Count > 0)
        {
            menu.Items.Add(new Separator());
            var move = new MenuItem { Header = Loc.T("S.Table.MoveTo") };
            var excluded = new HashSet<string>(sel.Where(r => r.IsGroup).SelectMany(r => TableTree.Descendants(r.Entry, Table).Select(x => x.Id))
                                                  .Concat(sel.Select(r => r.Entry.Id)));
            foreach (var g in Table.Where(x => x.IsGroup && !excluded.Contains(x.Id)))
            {
                var mi = new MenuItem { Header = new string(' ', TableTree.Depth(g, _byId) * 3) + "📁 " + g.Description };
                mi.Click += (_, _) => MoveTo(sel, g.Id);
                move.Items.Add(mi);
            }
            move.IsEnabled = move.Items.Count > 0;
            menu.Items.Add(move);
            Item("S.Table.MoveOut", () => MoveTo(sel, null), sel.Any(r => r.Entry.ParentId is not null));
        }

        if (one is { IsGroup: true })
        {
            menu.Items.Add(new Separator());
            var a = new MenuItem { Header = Loc.T("S.Table.ActivateChildren"), IsCheckable = true, IsChecked = one.Entry.ActivateChildren };
            a.Click += (_, _) => { one.Entry.ActivateChildren = a.IsChecked; SaveTable(); };
            menu.Items.Add(a);
            var h = new MenuItem { Header = Loc.T("S.Table.HideChildren"), IsCheckable = true, IsChecked = one.Entry.HideChildrenWhenOff };
            h.Click += (_, _) => { one.Entry.HideChildrenWhenOff = h.IsChecked; _cheatsView?.Refresh(); SaveTable(); };
            menu.Items.Add(h);
        }

        if (sel.Count > 0)
        {
            menu.Items.Add(new Separator());
            Item("S.Table.Remove", () => BtnRemoveCheat_Click(this, new RoutedEventArgs()));
        }
        CheatGrid.ContextMenu = menu;
    }

    private void MoveTo(List<CheatRow> rows, string? parentId)
    {
        foreach (var r in rows)
        {
            if (r.Entry.Id == parentId) continue;
            // al grupo destino: va al final (el orden de árbol lo reacomoda)
            r.Entry.ParentId = parentId;
            Table.Remove(r.Entry);
            Table.Add(r.Entry);
        }
        if (parentId is not null && _byId.TryGetValue(parentId, out var g) && g.Collapsed) g.Collapsed = false;
        RebuildCheatRows();
        SaveTable();
    }

    private async void BtnRemoveCheat_Click(object sender, RoutedEventArgs e)
    {
        var sel = CheatGrid.SelectedItems.OfType<CheatRow>().ToList();
        if (sel.Count == 0) return;
        var all = new List<CheatEntry>();
        foreach (var r in sel)
        {
            all.Add(r.Entry);
            if (r.IsGroup) all.AddRange(TableTree.Descendants(r.Entry, Table));
        }
        all = all.Distinct().ToList();
        if (all.Count > sel.Count &&
            MessageBox.Show(this, Loc.F("S.Msg.ConfirmRemoveGroup", all.Count), "Web CT Engine",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        await DeactivateEntriesAsync(all);
        foreach (var entry in all) Table.Remove(entry);
        RebuildCheatRows();
        SaveTable();
    }

    /// <summary>Antes de quitar filas: descongela sus valores y ejecuta [DISABLE] de sus scripts activos,
    /// para que no quede ningún truco funcionando sin fila en la tabla.</summary>
    private async Task DeactivateEntriesAsync(IEnumerable<CheatEntry> entries)
    {
        foreach (var entry in entries)
        {
            var row = _cheats.FirstOrDefault(x => x.Entry == entry);
            if (row is null || !row.Frozen || _s is not { IsConnected: true }) continue;
            try
            {
                if (row.IsValue) await _s.UnfreezeAsync(row.Path);
                else if (row.IsScript && ScriptSections.Parse(entry.Code ?? "").Toggle) await RunScriptAsync(row, false);
            }
            catch { }
        }
    }

    private async void BtnUnfreezeAll_Click(object sender, RoutedEventArgs e)
    {
        if (_s is not null) { try { await _s.UnfreezeAllAsync(); } catch { } }
        foreach (var r in ValueRows) r.Update(r.Value, false);
        foreach (var r in _vars) r.Update(r.Value, false);
        SaveTable();
    }

    /// <summary>Convierte "$gameParty._gold" o "$gameVariables._data[25]" en ruta JSON.</summary>
    private static GamePath? ParsePath(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (text.StartsWith('['))
            return GamePath.TryCreate(text, out var raw) ? raw : null;
        if (text.StartsWith("window.")) text = text[7..];
        var parts = new List<object>();
        foreach (Match m in Regex.Matches(text, @"\[\s*(\d+)\s*\]|\[\s*[""']([^""']+)[""']\s*\]|([^.\[\]]+)"))
        {
            if (m.Groups[1].Success) parts.Add(int.Parse(m.Groups[1].Value));
            else if (m.Groups[2].Success) parts.Add(m.Groups[2].Value);
            else parts.Add(m.Groups[3].Value.Trim());
        }
        return parts.Count > 0 && GamePath.TryCreate(JsonSerializer.Serialize(parts), out var gp) ? gp : null;
    }

    private static string PathToText(string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            var sb = new System.Text.StringBuilder();
            foreach (var el in d.RootElement.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.Number) sb.Append('[').Append(el.GetRawText()).Append(']');
                else if (sb.Length == 0) sb.Append(el.GetString());
                else sb.Append('.').Append(el.GetString());
            }
            return sb.ToString();
        }
        catch { return json; }
    }

    private void BtnAddPath_Click(object sender, RoutedEventArgs e)
    {
        var p = ParsePath(ManualPath.Text);
        if (p is null) { Status(Loc.T("S.Msg.BadPath")); return; }
        AddCheat(p.Value, "", PathToText(p.Value.Json));
        ManualPath.Clear();
    }

    private void ManualPath_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) BtnAddPath_Click(sender, e);
    }

    // ---------------------------------------------------------------- archivos .wcte

    private void BtnSaveTable_Click(object sender, RoutedEventArgs e)
    {
        if (Table.Count == 0) { Status(Loc.T("S.Msg.TableEmpty")); return; }
        var d = new SaveFileDialog
        {
            Filter = Loc.T("S.Dlg.WcteFilter"),
            FileName = string.Concat((_game?.Name ?? "tabla").Split(Path.GetInvalidFileNameChars())) + TableFile.Extension
        };
        if (d.ShowDialog(this) != true) return;
        try
        {
            new TableFile
            {
                Game = new TableGameInfo { Name = _game?.Name ?? "", ExePath = _gameIsTemp ? "" : _game?.ExePath ?? "", Kind = _game?.Kind ?? "" },
                Entries = Table
            }.Save(d.FileName);
            Status(Loc.F("S.Msg.Exported", d.FileName));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    private async void BtnOpenTable_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = Loc.T("S.Dlg.WcteOpenFilter") };
        if (d.ShowDialog(this) == true) await OpenTableFileAsync(d.FileName);
    }

    /// <summary>Importar = combinar las entradas de otro archivo con la tabla actual.</summary>
    private void BtnImportTable_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = Loc.T("S.Dlg.WcteOpenFilter") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var f = TableFile.Load(d.FileName);
            if (!ConfirmScripts(f)) return;
            EnsureTableOwner();
            int n = 0;
            foreach (var c in f.Entries)
            {
                if (c.IsValue && _game!.Table.Any(x => x.IsValue && x.PathJson == c.PathJson)) continue;
                _game!.Table.Add(c);
                n++;
            }
            RebuildCheatRows();
            SaveTable();
            Status(Loc.F("S.Msg.Imported", n) + (f.InvalidSkipped > 0 ? "  " + Loc.F("S.Msg.ImportSkipped", f.InvalidSkipped) : ""));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    /// <summary>Aviso cuando un archivo trae scripts: son código que corre dentro del juego.</summary>
    private bool ConfirmScripts(TableFile f)
    {
        if (f.ScriptCount == 0) return true;
        return MessageBox.Show(this, Loc.F("S.Msg.FileHasScripts", f.ScriptCount), "Web CT Engine",
                               MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
    }

    /// <summary>
    /// Abre un .wcte: busca el juego para el que se hizo, ofrece reconfigurarlo si la ruta
    /// ya no existe, carga la tabla (todo apagado) y ofrece abrir el juego.
    /// </summary>
    private async Task OpenTableFileAsync(string path)
    {
        TableFile f;
        try { f = TableFile.Load(path); }
        catch (Exception ex) { MessageBox.Show(this, Loc.F("S.Msg.BadTableFile", ex.Message), "Web CT Engine"); return; }
        if (!ConfirmScripts(f)) return;

        string gameName = string.IsNullOrWhiteSpace(f.Game.Name) ? Path.GetFileNameWithoutExtension(path) : f.Game.Name;
        GameEntry? g = null;
        bool exists = !string.IsNullOrEmpty(f.Game.ExePath) && File.Exists(f.Game.ExePath);

        if (exists)
            g = _cfg.Games.FirstOrDefault(x => SamePath(x.ExePath, f.Game.ExePath)) ?? AddGame(f.Game.ExePath, quiet: true);
        else
        {
            var byName = _cfg.Games.FirstOrDefault(x => string.Equals(x.Name, gameName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null && File.Exists(byName.ExePath) &&
                MessageBox.Show(this, Loc.F("S.Msg.UseKnownGame", gameName, byName.ExePath), "Web CT Engine",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                g = byName;
            else
            {
                string msg = byName is not null ? Loc.F("S.Msg.ReconfigureGame", gameName, f.Game.ExePath)
                                                : Loc.F("S.Msg.ConfigureGame", gameName, string.IsNullOrEmpty(f.Game.ExePath) ? "—" : f.Game.ExePath);
                if (MessageBox.Show(this, msg, "Web CT Engine", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    var d = new OpenFileDialog { Filter = Loc.T("S.Dlg.ExeFilter"), Title = gameName };
                    if (d.ShowDialog(this) == true)
                    {
                        if (byName is not null)
                        {
                            byName.ExePath = Path.GetFullPath(d.FileName);           // reconfigurar el que ya estaba
                            byName.Kind = GameDetector.Detect(d.FileName).KindText;
                            _games.FirstOrDefault(r => r.Entry == byName)?.Touch();
                            GamesGrid.Items.Refresh();
                            g = byName;
                        }
                        else g = AddGame(d.FileName, quiet: true);
                    }
                }
            }
        }

        if (g is not null)
        {
            if (g.Table.Count > 0)
            {
                var ans = MessageBox.Show(this, Loc.F("S.Msg.ReplaceTable", g.Name, g.Table.Count), "Web CT Engine",
                                          MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (ans == MessageBoxResult.Cancel) return;
                if (ans == MessageBoxResult.Yes)
                {
                    // Reemplazar: si es el juego conectado, primero se apagan los trucos que estén activos
                    if (_s is { IsConnected: true } && _game == g) await DeactivateEntriesAsync(g.Table.ToList());
                    g.Table.Clear();
                }
            }
            foreach (var c in f.Entries)
                if (!(c.IsValue && g.Table.Any(x => x.IsValue && x.PathJson == c.PathJson))) g.Table.Add(c);
            SaveCfg();
            GamesGrid.SelectedItem = _games.FirstOrDefault(r => r.Entry == g);

            bool connected = _s is { IsConnected: true };
            bool connectedToIt = connected && _game == g;
            if (connectedToIt) { RebuildCheatRows(); await PushWatchPathsAsync(); }
            else
            {
                // La tabla de B nunca se muestra mientras la sesión sigue conectada a A:
                // sus filas actuarían sobre el juego equivocado.
                if (connected)
                {
                    string cur = _game?.Name ?? _s!.Info.Title;
                    if (MessageBox.Show(this, Loc.F("S.Msg.SwitchTableConnected", cur, g.Name), "Web CT Engine",
                                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    {
                        Status(Loc.F("S.Msg.TableSavedFor", Path.GetFileName(path), g.Name, cur));
                        return;
                    }
                    await DisconnectAsync(false);
                }
                _game = g; _gameIsTemp = false;
                RebuildCheatRows();
            }
            Nav.SelectedIndex = PageTable;
            UpdateConnUi();
            Status(Loc.F("S.Msg.TableOpened", Path.GetFileName(path), g.Name, f.Entries.Count));

            if (!connectedToIt && MessageBox.Show(this, Loc.F("S.Msg.LaunchNow", g.Name), "Web CT Engine",
                                                  MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                await LaunchGameAsync(g);
        }
        else
        {
            // Sin juego: la tabla queda temporal (se puede guardar como .wcte o asociar después).
            // Si hay un juego conectado, solo se mezcla con su tabla si el usuario lo confirma.
            if (_s is { IsConnected: true })
            {
                string cur = _game?.Name ?? _s.Info.Title;
                if (MessageBox.Show(this, Loc.F("S.Msg.AddTableToConnected", Path.GetFileName(path), cur), "Web CT Engine",
                                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                EnsureTableOwner();
            }
            else { _game = new GameEntry { Name = gameName }; _gameIsTemp = true; }
            foreach (var c in f.Entries) _game!.Table.Add(c);
            RebuildCheatRows();
            Nav.SelectedIndex = PageTable;
            UpdateConnUi();
            Status(Loc.F("S.Msg.TableOpenedTemp", Path.GetFileName(path), f.Entries.Count));
        }
    }

    /// <summary>Otra instancia (p. ej. doble clic en un .wcte) le pasa el archivo a esta y se cierra:
    /// así nunca hay dos ventanas guardando config.json a la vez.</summary>
    public async Task HandleExternalOpenAsync(string? path)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;   // traerla al frente
        if (!string.IsNullOrEmpty(path) && path.EndsWith(TableFile.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            await OpenTableFileAsync(path);
    }

    // ---------------------------------------------------------------- asociación .wcte

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    private void BtnAssociate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("exe");
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.wcte")) k.SetValue("", "WebCTEngine.Table");
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\WebCTEngine.Table")) k.SetValue("", Loc.T("S.Set.WcteType"));
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\WebCTEngine.Table\DefaultIcon")) k.SetValue("", $"\"{exe}\",0");
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\WebCTEngine.Table\shell\open\command")) k.SetValue("", $"\"{exe}\" \"%1\"");
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            Status(Loc.T("S.Msg.Associated"));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    // ================================================================== variables

    private void VarKind_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VarKind.SelectedItem is Opt<string> o && o.Value != _varKind)
        {
            _varKind = o.Value;
            _ = ReloadVarsAsync();
        }
    }

    private async Task ReloadVarsAsync()
    {
        if (_s is not { IsConnected: true } || string.IsNullOrEmpty(_varKind) || VarKind.SelectedItem is null) return;
        try
        {
            var rows = await _s.VarsAsync(_varKind);
            _vars.Clear();
            foreach (var r in rows)
            {
                var vm = new VarRowVm { Id = r.Id, Name = r.Name, Kind = _varKind, Path = r.Path };
                vm.Update(Loc.Fmt(r.Value), r.Locked);
                vm.ValueEdited += async x => await WriteRowAsync(x);
                vm.FrozenToggled += async x => await FreezeRowAsync(x);
                _vars.Add(vm);
            }
            VarsEmpty.Text = rows.Count == 0 ? Loc.T("S.Vars.Empty") : Loc.F("S.Vars.Count", rows.Count);
        }
        catch (Exception ex) { VarsEmpty.Text = ex.Message; }
    }

    private async void BtnVarsRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) return;
        try
        {
            await _s!.RefreshInfoAsync();
            UpdateConnUi();
            BuildVarKinds();
            BuildConsoleTemplates();
            await ReloadVarsAsync();
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    private bool VarFilterPredicate(object o)
    {
        if (o is not VarRowVm v) return false;
        if (VarNonZero.IsChecked == true && (v.Value is "" or "0" or "false")) return false;
        string f = VarFilter.Text.Trim();
        return f.Length == 0 || v.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || v.Id.ToString() == f ||
               v.Value.Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    private void VarFilter_TextChanged(object sender, TextChangedEventArgs e) => _varsView?.Refresh();
    private void VarNonZero_Click(object sender, RoutedEventArgs e) => _varsView?.Refresh();

    private void BtnAddVars_Click(object sender, RoutedEventArgs e)
    {
        foreach (var v in VarsGrid.SelectedItems.OfType<VarRowVm>().ToList()) AddCheat(v.Path, v.Label, PathToText(v.Path.Json));
    }

    // ================================================================== grupo (RPG Maker)

    private async Task RefreshPartyAsync(bool force)
    {
        if (_s is not { IsConnected: true } s) { PartyMsg.Text = Loc.T("S.Msg.NotConnected"); return; }
        if (!s.Info.IsRpgMaker) { PartyMsg.Text = Loc.T("S.Party.NotRm"); _actors.Clear(); _inv.Clear(); return; }
        RmParty? p;
        try { p = await s.RmPartyAsync(); } catch (Exception ex) { PartyMsg.Text = ex.Message; return; }
        if (p is null) { PartyMsg.Text = Loc.T("S.Vars.Empty"); return; }
        PartyMsg.Text = "";
        if (force || !PartyGold.IsKeyboardFocusWithin) PartyGold.Text = p.Gold.ToString();

        // personajes: si cambió quién está en el grupo, reconstruir
        if (_actors.Select(a => a.Id).SequenceEqual(p.Actors.Select(a => a.Id)))
            for (int i = 0; i < p.Actors.Count; i++) _actors[i].Update(p.Actors[i]);
        else
        {
            _actors.Clear();
            foreach (var a in p.Actors)
            {
                var row = new ActorRow { Id = a.Id, Name = a.Name };
                row.Update(a);
                row.Edited += async (r, field, value) => await EditActorAsync(r, field, value);
                _actors.Add(row);
            }
        }

        // inventario: mismo orden → solo cantidades
        bool same = _inv.Count == p.Inv.Count;
        for (int i = 0; same && i < p.Inv.Count; i++) same = _inv[i].Kind == p.Inv[i].Kind && _inv[i].Id == p.Inv[i].Id;
        if (same)
        {
            bool ownedChanged = false;
            for (int i = 0; i < p.Inv.Count; i++)
            {
                bool before = _inv[i].Owned;
                _inv[i].Update(p.Inv[i].Count);
                ownedChanged |= before != _inv[i].Owned;
            }
            if (ownedChanged && InvOwned.IsChecked == true) _invView?.Refresh();
        }
        else
        {
            _inv.Clear();
            foreach (var it in p.Inv)
            {
                var row = new InvRow { Kind = it.Kind, Id = it.Id, Name = it.Name };
                row.Update(it.Count);
                row.Edited += async r => await EditItemAsync(r);
                _inv.Add(row);
            }
        }
    }

    private async Task EditActorAsync(ActorRow r, string field, string value)
    {
        if (!CheckConnected()) return;
        if (!double.TryParse(value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                             System.Globalization.CultureInfo.InvariantCulture, out double v)) { Status(Loc.T("S.Msg.WriteFail")); return; }
        bool ok = await _s!.RmSetActorAsync(r.Id, field, v);
        Status(ok ? Loc.T("S.Msg.Written") : Loc.T("S.Msg.WriteFail"));
        await RefreshPartyAsync(false);
    }

    private async Task EditItemAsync(InvRow r)
    {
        if (!CheckConnected()) return;
        if (!int.TryParse(r.Count, out int n) || n < 0) { Status(Loc.T("S.Msg.WriteFail")); return; }
        int now = await _s!.RmSetItemAsync(r.Kind, r.Id, n);
        Status(Loc.F("S.Msg.ItemSet", r.Name, now));
        r.Update(now);
    }

    private async void BtnSetGold_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) return;
        if (!long.TryParse(PartyGold.Text.Trim(), out long g) || g < 0) { Status(Loc.T("S.Msg.WriteFail")); return; }
        long now = await _s!.RmSetGoldAsync(g);
        PartyGold.Text = now.ToString();
        Status(Loc.F("S.Msg.GoldSet", now));
    }

    private void PartyGold_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) BtnSetGold_Click(sender, e);
    }

    private async void BtnPartyRefresh_Click(object sender, RoutedEventArgs e) => await RefreshPartyAsync(true);
    private void InvFilter_Changed(object sender, RoutedEventArgs e) => _invView?.Refresh();

    // ================================================================== comparar A/B

    private async void BtnSnapA_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) return;
        CmpStatus.Text = Loc.T("S.Scan.Busy");
        try
        {
            var snap = await _s!.SnapshotAsync("A");
            _cmp.Clear();
            CmpStatus.Text = Loc.F("S.Cmp.SnapADone", snap.Count);
        }
        catch (Exception ex) { CmpStatus.Text = ex.Message; }
    }

    private async void BtnSnapB_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) return;
        CmpStatus.Text = Loc.T("S.Scan.Busy");
        try
        {
            await _s!.SnapshotAsync("B");
            var d = await _s.DiffAsync();
            if (d.Missing == "A") { CmpStatus.Text = Loc.T("S.Cmp.NeedA"); return; }
            _cmp.Clear();
            foreach (var r in d.Rows)
                _cmp.Add(new DiffRowVm
                {
                    Path = r.Path, PathText = r.PathText,
                    Label = string.IsNullOrEmpty(r.Label) ? r.PathText : r.Label,
                    A = r.A.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined ? "—" : Loc.Fmt(r.A),
                    B = r.B.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined ? "—" : Loc.Fmt(r.B)
                });
            CmpStatus.Text = Loc.F("S.Cmp.Done", d.Total) + (d.Total > d.Rows.Count ? "  " + Loc.F("S.Scan.Showing", d.Rows.Count) : "");
        }
        catch (Exception ex) { CmpStatus.Text = ex.Message; }
    }

    private void CmpFilter_Changed(object sender, TextChangedEventArgs e) => _cmpView?.Refresh();

    private void BtnAddCmp_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in CmpGrid.SelectedItems.OfType<DiffRowVm>().ToList()) AddCheat(r.Path, r.Label, r.PathText);
    }

    private void CmpGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CmpGrid.SelectedItem is DiffRowVm r) AddCheat(r.Path, r.Label, r.PathText);
    }

    // ================================================================== monitor

    private async void WatchOn_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) { WatchOn.IsChecked = false; return; }
        await _s!.SetWatchAsync(WatchOn.IsChecked == true);
    }

    private async void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        _log.Clear(); _logByK.Clear();
        if (_s is not null) { try { await _s.ClearLogAsync(); } catch { } }
    }

    private bool LogFilterPredicate(object o)
    {
        if (o is not LogRow r) return false;
        if (OnlyBlocked.IsChecked == true && !r.Blocked) return false;
        string f = LogFilter.Text.Trim();
        return f.Length == 0 || r.Label.Contains(f, StringComparison.OrdinalIgnoreCase) ||
               r.PathText.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Source.Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    private void LogFilter_Changed(object sender, RoutedEventArgs e) => _logView?.Refresh();

    private void BtnAddLog_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in LogGrid.SelectedItems.OfType<LogRow>().ToList()) AddCheat(r.Path, r.Label, r.PathText);
    }

    private void MergeLog(List<LogEntry> entries)
    {
        foreach (var e in entries)
        {
            _logSeq = Math.Max(_logSeq, e.N);
            string time = e.Time.ToString("HH:mm:ss");
            if (_logByK.TryGetValue(e.K, out var row))
            {
                row.New = Loc.Fmt(e.Val);
                row.Count = e.Count;
                row.TimeText = time;
                continue;
            }
            row = new LogRow
            {
                K = e.K, Path = e.Path, PathText = e.PathText,
                Label = string.IsNullOrEmpty(e.Label) ? e.PathText : e.Label,
                Old = Loc.Fmt(e.Old), Source = e.Source, Blocked = e.Blocked
            };
            row.New = Loc.Fmt(e.Val);
            row.Count = e.Count;
            row.TimeText = time;
            _logByK[e.K] = row;
            _log.Insert(0, row);
        }
        while (_log.Count > MaxLogRows)
        {
            var last = _log[^1];
            _logByK.Remove(last.K);
            _log.RemoveAt(_log.Count - 1);
        }
    }

    // ================================================================== consola

    private sealed class TemplateItem(ScriptTemplate t, string lang)
    {
        public ScriptTemplate T { get; } = t;
        public override string ToString() => T.Name(lang);
    }

    /// <summary>Ejemplos según el motor conectado (o todos si no hay juego).</summary>
    private void BuildConsoleTemplates()
    {
        var list = _s is { IsConnected: true }
            ? ScriptTemplates.For(ScriptTemplates.EngineOf(_s.Info))
            : ScriptTemplates.All;
        ConsoleTemplates.ItemsSource = list.Select(t => new TemplateItem(t, CurrentLang)).ToList();
        ConsoleTemplates.SelectedIndex = ConsoleTemplates.Items.Count > 0 ? 0 : -1;
    }

    private void BtnConsoleInsert_Click(object sender, RoutedEventArgs e)
    {
        if (ConsoleTemplates.SelectedItem is not TemplateItem it) return;
        if (string.IsNullOrWhiteSpace(ConsoleInput.Text)) ConsoleInput.Text = it.T.Code;
        else ConsoleInput.SelectedText = it.T.Code;
        ConsoleInput.Focus();
    }

    private async void BtnConsoleSaveScript_Click(object sender, RoutedEventArgs e)
    {
        string name = ConsoleTemplates.SelectedItem is TemplateItem it && ConsoleInput.Text.Trim() == it.T.Code.Trim()
            ? it.T.Name(CurrentLang) : "";
        await NewScriptAsync(name, ConsoleInput.Text);
    }

    private async void BtnRun_Click(object sender, RoutedEventArgs e) => await RunConsoleAsync();

    private async void ConsoleInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            await RunConsoleAsync();
        }
    }

    private async Task RunConsoleAsync()
    {
        if (!CheckConnected()) return;
        string code = ConsoleInput.Text;
        if (string.IsNullOrWhiteSpace(code)) return;
        string res = await _s!.EvalAsync(code);
        ConsoleOutput.AppendText($"> {code.Trim()}\n{res}\n\n");
        ConsoleOutput.ScrollToEnd();
    }

    // ================================================================== ajustes

    private void Settings_LostFocus(object sender, RoutedEventArgs e)
    {
        _cfg.LeProcPath = LePath.Text.Trim();
        if (int.TryParse(BasePort.Text, out int p) && p is > 1024 and < 65000) _cfg.BasePort = p;
        else BasePort.Text = _cfg.BasePort.ToString();
        if (int.TryParse(RefreshMs.Text, out int ms) && ms is >= 150 and <= 5000)
        {
            _cfg.RefreshMs = ms;
            _timer.Interval = TimeSpan.FromMilliseconds(ms);
        }
        else RefreshMs.Text = _cfg.RefreshMs.ToString();
        SaveCfg();
    }

    private void BtnDetectLe_Click(object sender, RoutedEventArgs e)
    {
        var p = ConfigStore.FindLeProc();
        if (p is null) { Status(Loc.T("S.Msg.LeNotFound")); return; }
        LePath.Text = p;
        Settings_LostFocus(sender, e);
    }

    private void BtnBrowseLe_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "LEProc.exe|LEProc.exe|*.exe|*.exe" };
        if (d.ShowDialog(this) != true) return;
        LePath.Text = d.FileName;
        Settings_LostFocus(sender, e);
    }

    private void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } r) { Status(Loc.T("S.Msg.SelectGame")); return; }
        try
        {
            Status(GameLauncher.RestoreOriginal(r.ExePath) ? Loc.T("S.Msg.Restored") : Loc.T("S.Msg.NotPatched"));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    // ================================================================== edición en tablas

    private void Grid_BeginningEdit(object? sender, DataGridBeginningEditEventArgs e) => _editing = true;

    private void Grid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.InvokeAsync(() => { _editing = false; }, DispatcherPriority.Background);

    /// <summary>Supr fuera de una celda en edición (en edición borra texto normal).</summary>
    private static bool IsDeleteOnRow(KeyEventArgs e) =>
        e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None &&
        e.OriginalSource is not TextBox && e.OriginalSource is not ComboBox;

    private void CheatGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsDeleteOnRow(e) || _editing || CheatGrid.SelectedItems.Count == 0) return;
        e.Handled = true;
        // Supr sobre la celda Valor borra el número para escribir otro (como en Excel), no quita la fila
        if (CheatGrid.CurrentColumn == CheatValueColumn && CheatGrid.CurrentItem is CheatRow { IsValue: true })
        {
            CheatGrid.BeginEdit();
            Dispatcher.BeginInvoke(() => { if (Keyboard.FocusedElement is TextBox tb) tb.Clear(); },
                                   System.Windows.Threading.DispatcherPriority.Input);
            return;
        }
        int n = CheatGrid.SelectedItems.Count;
        string what = n == 1 && CheatGrid.SelectedItem is CheatRow one ? "«" + one.Description + "»" : n.ToString();
        if (MessageBox.Show(this, Loc.F("S.Msg.ConfirmRemoveRows", what), "Web CT Engine",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        BtnRemoveCheat_Click(sender, e);
    }

    private void GamesGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsDeleteOnRow(e) || SelectedGame is null) return;
        e.Handled = true;
        BtnRemoveGame_Click(sender, e);
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        DependencyObject? cur = d;
        while (cur is not null and not T)
            cur = cur is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur);
        return cur as T;
    }

    // ================================================================== refresco periódico

    private async void Timer_Tick(object? sender, EventArgs e)
    {
        if (_busy || _s is not { IsConnected: true } s) return;
        _busy = true;
        try
        {
            int page = _page;
            _tick++;

            // Al principio el juego puede no haber terminado de cargar (p. ej. Tyrano aún sin iniciar):
            // se revisa el motor más seguido durante los primeros segundos.
            if (_tick % 10 == 0 || (_tick < 40 && _tick % 2 == 0))
            {
                bool wasInGame = s.Info.InGame;
                string prevProfile = s.Info.Profile;
                await s.RefreshInfoAsync();
                UpdateConnUi();
                if (prevProfile != s.Info.Profile)
                {
                    BuildVarKinds();
                    BuildConsoleTemplates();
                    await ReloadVarsAsync();
                }
                else if (!wasInGame && s.Info.InGame && page == PageVars) await ReloadVarsAsync();
            }

            // Variables vacías (juego cargando o en el título): reintentar solo
            if (page == PageVars && _vars.Count == 0 && _tick % 4 == 0 && VarKind.SelectedItem is not null)
                await ReloadVarsAsync();

            if (page == PageParty && !_editing)
            {
                await RefreshPartyAsync(false);
            }
            else if (page == PageTable && _cheats.Any(r => r.IsValue) && !_editing)
            {
                await RefreshTableValuesAsync();
            }
            else if (page == PageScanner && _results.Count > 0)
            {
                var rows = _results.Take(300).ToList();
                var rr = await s.ReadAsync(rows.Select(r => r.Path).ToList());
                for (int i = 0; i < rows.Count && i < rr.Count; i++)
                    rows[i].Value = rr[i].Exists ? Loc.Fmt(rr[i].Value) : "?";
            }
            else if (page == PageVars && _vars.Count > 0 && !_editing && !string.IsNullOrEmpty(_varKind))
            {
                var rows = await s.VarsAsync(_varKind);
                // Misma lista de rutas en el mismo orden → actualizar valores; si cambió algo, recargar
                bool sameLayout = rows.Count == _vars.Count;
                for (int i = 0; sameLayout && i < rows.Count; i++)
                    sameLayout = rows[i].PathRaw.GetRawText() == _vars[i].Path.Json;
                if (sameLayout)
                    for (int i = 0; i < rows.Count; i++) _vars[i].Update(Loc.Fmt(rows[i].Value), rows[i].Locked);
                else await ReloadVarsAsync();
            }

            if (page != PageTable && _tick % 2 == 0 && _cheats.Any(r => r.IsValue && r.Entry.Frozen))
            {
                // En otras pestañas también se vigilan los congelados de la tabla (sin redibujar valores)
                await RefreshTableValuesAsync(updateValues: false);
            }

            if (WatchOn.IsChecked == true)
            {
                var entries = await s.LogSinceAsync(_logSeq);
                if (entries.Count > 0) MergeLog(entries);
            }
        }
        catch (Exception ex) { Status(ex.Message); }
        finally { _busy = false; }
    }
}
