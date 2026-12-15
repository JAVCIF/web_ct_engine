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

// Parte de MainWindow: Variables (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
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
                ApplyMeaning(vm);
                vm.MeaningEdited += OnMeaningEdited;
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

    // ================================================================== nombres de variables (japonés)

    private sealed record UsageVm(string Where, string LineText, string What, string TextJoined);
    private readonly System.Windows.Threading.DispatcherTimer _usageTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private int _usageReq;

    private static string NameKey(VarRowVm v) => $"{v.Kind}:{v.Id}";

    /// <summary>Significado de una fila: tu nombre; si no, la traducción guardada; si no, la glosa del glosario.</summary>
    private void ApplyMeaning(VarRowVm v)
    {
        if (_game?.VarNames.TryGetValue(NameKey(v), out var mine) == true && mine.Length > 0) { v.SetMeaning(mine, auto: false); return; }
        string lang = CurrentLang == "en" ? "en" : "es";
        if (_game?.NameCache.TryGetValue(lang + "|" + v.Name, out var tr) == true && tr.Length > 0) { v.SetMeaning(tr, auto: true); return; }
        v.SetMeaning(Core.Names.Glossary.Gloss(v.Name, lang), auto: true);
    }

    private void OnMeaningEdited(VarRowVm v)
    {
        EnsureTableOwner();
        string text = v.Meaning.Trim();
        if (text.Length == 0) _game!.VarNames.Remove(NameKey(v));
        else _game!.VarNames[NameKey(v)] = text.Length > 120 ? text[..120] : text;
        if (!_gameIsTemp) SaveCfg();
        ApplyMeaning(v);   // vacío → vuelve la traducción/glosa automática
    }

    private void RefreshMeanings()
    {
        foreach (var v in _vars) ApplyMeaning(v);
    }

    private void VarsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _usageTimer.Stop();
        _usageTimer.Start();   // espera a que el usuario se detenga (las flechas no cargan cada fila)
    }

    private async void UsageTimer_Tick(object? sender, EventArgs e)
    {
        _usageTimer.Stop();
        int req = ++_usageReq;
        if (VarsGrid.SelectedItems.Count != 1 || VarsGrid.SelectedItem is not VarRowVm v || v.Kind is not ("var" or "sw"))
        {
            UsageList.ItemsSource = null;
            UsageInfo.Text = Loc.T("S.Names.UsagePick");
            return;
        }
        if (_s is not { IsConnected: true } s || !s.Info.IsRpgMaker)
        {
            UsageList.ItemsSource = null;
            UsageInfo.Text = Loc.T("S.Names.UsageRmOnly");
            return;
        }
        UsageInfo.Text = Loc.T("S.Names.UsageLoading");
        try
        {
            var u = await s.VarUsageAsync(v.Kind, v.Id);
            if (req != _usageReq) return;   // el usuario ya eligió otra
            UsageList.ItemsSource = u.Rows.Select(r => new UsageVm(
                r.Where, r.Line > 0 ? " · " + Loc.F("S.Names.Line", r.Line) : "", r.What,
                r.Text.Count > 0 ? "“" + string.Join("”  “", r.Text) + "”" : "")).ToList();
            UsageInfo.Text = !u.Supported ? Loc.T("S.Names.UsageRmOnly")
                           : u.Total == 0 ? Loc.F("S.Names.UsageNone", u.Maps)
                           : Loc.F("S.Names.UsageCount", u.Total, u.Maps);
        }
        catch (Exception ex) { if (req == _usageReq) UsageInfo.Text = ex.Message; }
    }

    private async void BtnTranslateNames_Click(object sender, RoutedEventArgs e)
    {
        if (_vars.Count == 0) { Status(Loc.T("S.Names.NothingToTranslate")); return; }
        if (string.IsNullOrEmpty(_cfg.Translator))
        {
            if (MessageBox.Show(this, Loc.T("S.Names.EnableFirst"), "Web CT Engine", MessageBoxButton.YesNo, MessageBoxImage.Information)
                == MessageBoxResult.Yes) Nav.SelectedIndex = PageSettings;
            return;
        }
        if (_cfg.Translator == "deepl" && string.IsNullOrWhiteSpace(_cfg.DeepLKey))
        {
            Status(Loc.T("S.Names.NeedKey"));
            Nav.SelectedIndex = PageSettings;
            return;
        }
        EnsureTableOwner();
        string lang = CurrentLang == "en" ? "en" : "es";
        var pending = _vars.Select(v => v.Name)
                           .Where(n => Core.Names.Glossary.HasJapanese(n) && !_game!.NameCache.ContainsKey(lang + "|" + n))
                           .Distinct().ToList();
        if (pending.Count == 0) { Status(Loc.T("S.Names.AllCached")); return; }
        string provider = _cfg.Translator == "deepl" ? "DeepL" : "Google";
        // Siempre se avisa qué sale de la PC: solo nombres, nunca valores ni datos del juego
        if (MessageBox.Show(this, Loc.F("S.Names.Confirm", pending.Count, provider), "Web CT Engine",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        BtnTranslateNames.IsEnabled = false;
        Status(Loc.F("S.Names.Translating", pending.Count, provider));
        try
        {
            var res = await Core.Names.NameTranslator.TranslateAsync(_cfg.Translator, _cfg.DeepLKey, lang, pending);
            foreach (var (k, v) in res) if (!string.IsNullOrWhiteSpace(v)) _game!.NameCache[lang + "|" + k] = v.Trim();
            if (!_gameIsTemp) SaveCfg();
            RefreshMeanings();
            Status(Loc.F("S.Names.Translated", res.Count, provider));
        }
        catch (Exception ex) { Status(Loc.F("S.Names.TranslateFail", provider, ex.Message)); }
        finally { BtnTranslateNames.IsEnabled = true; }
    }

    private void AutoRestoreBox_Click(object sender, RoutedEventArgs e)
    {
        _cfg.AutoRestore = AutoRestoreBox.IsChecked == true;
        GameLauncher.AutoRestore = _cfg.AutoRestore;
        SaveCfg();
    }

    private void TranslatorBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _cfg.Translator = (TranslatorBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        DeepLKeyBox.IsEnabled = _cfg.Translator == "deepl";
        SaveCfg();
    }
}
