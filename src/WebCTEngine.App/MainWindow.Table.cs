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

// Parte de MainWindow: Table (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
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
        _watchedKeys = null;
        var paths = ValueRows.Select(c => c.Path).Concat(WatchExtra).DistinctBy(PathKey).ToList();
        try { await s.SetWatchPathsAsync(paths); } catch { }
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

        var values = SelectedPaths(CheatGrid);
        if (values.Count > 0)
        {
            menu.Items.Add(new Separator());
            AddSendItems(menu, values, toTable: false);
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

}
