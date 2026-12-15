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

// Parte de MainWindow: Editing (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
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
}
