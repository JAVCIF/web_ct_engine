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
        ResultsGrid.ContextMenu = new ContextMenu();  // se llenan al abrirse (SendGrid_ContextMenuOpening)
        VarsGrid.ContextMenu = new ContextMenu();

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
        DeepLKeyBox.Text = _cfg.DeepLKey;
        AutoRestoreBox.IsChecked = _cfg.AutoRestore;
        GameLauncher.AutoRestore = _cfg.AutoRestore;
        TranslatorBox.SelectedIndex = _cfg.Translator switch { "google" => 1, "deepl" => 2, _ => 0 };
        DeepLKeyBox.IsEnabled = _cfg.Translator == "deepl";
        _usageTimer.Tick += UsageTimer_Tick;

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
        // Juegos cerrados: deshacer lo que Web CT les agregó (si está activado) y borrar los
        // WebCT_Scripts.dat que quedaron de restaurar con el juego abierto
        _ = Task.Run(() =>
        {
            foreach (var g in _cfg.Games.ToList())
                try
                {
                    if (_cfg.AutoRestore) GameLauncher.RestoreIfIdle(g.ExePath);
                    if (RgssBridge.Version(g.ExePath) is not null) RgssBridge.CleanupStale(g.ExePath);
                }
                catch { }
        });
        UpdateSendInfo();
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
        RefreshMeanings();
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

}
