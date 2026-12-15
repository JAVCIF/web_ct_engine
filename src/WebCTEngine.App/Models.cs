using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using WebCTEngine.Core;
using WebCTEngine.Core.Config;

namespace WebCTEngine.App;

/// <summary>Textos traducibles (Strings/es.xaml, Strings/en.xaml).</summary>
public static class Loc
{
    public static string T(string key) => Application.Current?.TryFindResource(key) as string ?? key;
    public static string F(string key, params object?[] args) => string.Format(T(key), args);

    public static string Fmt(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "",
        JsonValueKind.Number => e.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => e.GetRawText()
    };
}

/// <summary>Opción de ComboBox con texto traducible.</summary>
public sealed class Opt<T>(T value, string key)
{
    public T Value { get; } = value;
    public string Key { get; } = key;
    public override string ToString() => Loc.T(Key);
}

public abstract class Notify : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Raise(n); return true;
    }
}

public sealed class GameRow(GameEntry e) : Notify
{
    public GameEntry Entry { get; } = e;
    public event Action<GameRow>? Changed;

    public string Name { get => Entry.Name; set { if (Entry.Name != value) { Entry.Name = value; Raise(); Changed?.Invoke(this); } } }
    public string Kind => Entry.Kind;
    public string ExePath => Entry.ExePath;
    public bool UseLocaleEmulator
    {
        get => Entry.UseLocaleEmulator;
        set { if (Entry.UseLocaleEmulator != value) { Entry.UseLocaleEmulator = value; Raise(); Changed?.Invoke(this); } }
    }
    public string LastPlayedText => Entry.LastPlayed == default ? "—" : Entry.LastPlayed.ToString("g");
    public void Touch() => Raise(nameof(LastPlayedText));
}

public sealed class ResultRow : Notify
{
    private string _value = "";
    public required GamePath Path { get; init; }
    public required string Label { get; init; }
    public required string PathText { get; init; }
    public required string Previous { get; init; }
    public string Value { get => _value; set => Set(ref _value, value); }
}

/// <summary>Fila editable con valor y congelado (tabla de trucos y tabla de variables).</summary>
public abstract class EditableRow : Notify
{
    private string _value = "";
    private bool _frozen;
    private bool _silent;

    public required GamePath Path { get; init; }
    public event Action<EditableRow>? ValueEdited;
    public event Action<EditableRow>? FrozenToggled;

    public string Value
    {
        get => _value;
        set { if (Set(ref _value, value) && !_silent) ValueEdited?.Invoke(this); }
    }

    public bool Frozen
    {
        get => _frozen;
        set { if (Set(ref _frozen, value)) { OnFrozenChanged(value); if (!_silent) FrozenToggled?.Invoke(this); } }
    }

    protected virtual void OnFrozenChanged(bool v) { }

    /// <summary>Actualiza desde el juego sin disparar eventos de edición.</summary>
    public void Update(string value, bool frozen)
    {
        _silent = true;
        try { Value = value; Frozen = frozen; }
        finally { _silent = false; }
    }
}

public sealed class CheatRow : EditableRow
{
    public required CheatEntry Entry { get; init; }
    public required string PathText { get; init; }
    public int Depth { get; init; }
    public string Description
    {
        get => Entry.Description;
        set { if (Entry.Description != value) { Entry.Description = value; Raise(); DescriptionEdited?.Invoke(this); } }
    }
    public event Action<CheatRow>? DescriptionEdited;

    public bool IsValue => Entry.IsValue;
    public bool IsScript => Entry.IsScript;
    public bool IsGroup => Entry.IsGroup;
    public Thickness Indent => new(Depth * 20, 0, 0, 0);
    public string Arrow => IsGroup ? (Entry.Collapsed ? "▸" : "▾") : "";
    public string Icon => IsGroup ? "📁" : IsScript ? "⚡" : "";
    public void RefreshArrow() => Raise(nameof(Arrow));

    // casilla: congelar (valor) / activar (script, grupo)
    protected override void OnFrozenChanged(bool v)
    {
        if (Entry.IsValue) Entry.Frozen = v; else Entry.Active = v;
    }
}

public sealed class VarRowVm : EditableRow
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public required string Kind { get; init; }

    private string _meaning = "";
    private bool _auto = true;
    /// <summary>Lo que significa: el nombre del usuario, o (en cursiva) traducción/glosa automática.</summary>
    public string Meaning
    {
        get => _meaning;
        set { if (Set(ref _meaning, value ?? "")) MeaningEdited?.Invoke(this); }
    }
    public bool MeaningIsAuto { get => _auto; set => Set(ref _auto, value); }
    public event Action<VarRowVm>? MeaningEdited;

    /// <summary>Actualiza el significado sin disparar la edición del usuario.</summary>
    public void SetMeaning(string text, bool auto)
    {
        _meaning = text;
        Raise(nameof(Meaning));
        MeaningIsAuto = auto;
    }

    public string Label
    {
        get
        {
            string extra = string.IsNullOrWhiteSpace(Meaning) ? "" : $" ({Meaning})";
            return Kind switch
            {
                "var" => $"Variable {Id}: {Name}{extra}",
                "sw" => $"Switch {Id}: {Name}{extra}",
                _ => $"{Kind}.{Name}"
            };
        }
    }
}

public sealed class LogRow : Notify
{
    private string _new = "";
    private int _count;
    private string _time = "";
    public required int K { get; init; }
    public required GamePath Path { get; init; }
    public required string Label { get; init; }
    public required string PathText { get; init; }
    public required string Old { get; init; }
    public required string Source { get; init; }
    public required bool Blocked { get; init; }
    public string BlockedText => Blocked ? "✔" : "";
    public string New { get => _new; set => Set(ref _new, value); }
    public int Count { get => _count; set => Set(ref _count, value); }
    public string TimeText { get => _time; set => Set(ref _time, value); }
}

public sealed class OpenGameItem(WebCTEngine.Core.Launch.OpenGame g)
{
    public WebCTEngine.Core.Launch.OpenGame Game { get; } = g;
    public override string ToString() => $"{Loc.T("S.Conn.Port")} {Game.Port}  —  {Game.Title}   ({Game.Browser})";
}

/// <summary>Fila de personaje (panel Grupo). Los cambios del usuario disparan Edited(campo).</summary>
public sealed class ActorRow : Notify
{
    private readonly Dictionary<string, string> _v = new();
    private bool _silent;
    public required int Id { get; init; }
    public required string Name { get; init; }
    public event Action<ActorRow, string, string>? Edited;

    private string Get(string f) => _v.TryGetValue(f, out var x) ? x : "";
    private void Put(string f, string value, string prop)
    {
        if (Get(f) == value) return;
        _v[f] = value;
        Raise(prop);
        if (!_silent) Edited?.Invoke(this, f, value);
    }

    public string Level { get => Get("level"); set => Put("level", value, nameof(Level)); }
    public string Hp { get => Get("hp"); set => Put("hp", value, nameof(Hp)); }
    public string Mhp { get => Get("mhp"); set => Put("mhp", value, nameof(Mhp)); }
    public string Mp { get => Get("mp"); set => Put("mp", value, nameof(Mp)); }
    public string Mmp { get => Get("mmp"); set => Put("mmp", value, nameof(Mmp)); }
    public string Tp { get => Get("tp"); set => Put("tp", value, nameof(Tp)); }
    public string Exp { get => Get("exp"); set => Put("exp", value, nameof(Exp)); }

    public void Update(RmActor a)
    {
        _silent = true;
        try
        {
            Level = a.Level.ToString(); Hp = Num(a.Hp); Mhp = Num(a.Mhp); Mp = Num(a.Mp);
            Mmp = Num(a.Mmp); Tp = Num(a.Tp); Exp = Num(a.Exp);
        }
        finally { _silent = false; }
    }

    private static string Num(double d) => d.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Fila de inventario (panel Grupo).</summary>
public sealed class InvRow : Notify
{
    private string _count = "0";
    private bool _silent;
    public required string Kind { get; init; }
    public required int Id { get; init; }
    public required string Name { get; init; }
    public string KindText => Loc.T("S.Kind." + Kind);
    public event Action<InvRow>? Edited;
    public bool Owned => _count != "0";
    public string Count
    {
        get => _count;
        set { if (Set(ref _count, value) && !_silent) Edited?.Invoke(this); }
    }
    public void Update(int n)
    {
        _silent = true;
        try { Count = n.ToString(); } finally { _silent = false; }
    }
}

public sealed class DiffRowVm
{
    public required GamePath Path { get; init; }
    public required string Label { get; init; }
    public required string PathText { get; init; }
    public required string A { get; init; }
    public required string B { get; init; }
    /// <summary>"≠" si cambió entre A y B, "=" si no (solo en «Solo las enviadas»).</summary>
    public string Mark { get; init; } = "";
}
