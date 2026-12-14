using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;

namespace WebCTEngine.App;

public partial class App : Application
{
    // Una sola ventana por usuario: si ya hay una abierta, la nueva le pasa el archivo y se cierra.
    // (Dos ventanas cargarían cada una su copia de config.json y se pisarían al guardar.)
    private const string MutexName = @"Local\WebCTEngine.SingleInstance";
    private static readonly string PipeName = "WebCTEngine.Open." + Environment.UserName;
    private static Mutex? _single;

    /// <summary>"es" o "en". Cambia el diccionario de textos en caliente.</summary>
    public static void SetLanguage(string lang)
    {
        lang = lang == "en" ? "en" : "es";
        var merged = Current.Resources.MergedDictionaries;
        var old = merged.FirstOrDefault(d => d.Source?.OriginalString.Contains("Strings/") == true);
        var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Strings/{lang}.xaml", UriKind.Absolute) };
        if (old is null) merged.Add(dict);
        else merged[merged.IndexOf(old)] = dict;
    }

    public static string SystemLanguage =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? "es" : "en";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, MutexName, out bool first);
        if (!first && SendToRunning(e.Args.FirstOrDefault() ?? ""))
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show(ex.Exception.Message, "Web CT Engine", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        var w = new MainWindow(e.Args);
        MainWindow = w;
        w.Show();
        if (first) _ = ListenAsync(w);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _single?.ReleaseMutex(); } catch { }
        _single?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Manda la ruta a la ventana abierta. false si no responde (entonces esta sigue normal).</summary>
    private static bool SendToRunning(string arg)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            c.Connect(3000);
            var b = Encoding.UTF8.GetBytes(arg.Length > 0 ? Path.GetFullPath(arg) : "");
            c.Write(b, 0, b.Length);
            c.Flush();
            return true;
        }
        catch { return false; }
    }

    private static async Task ListenAsync(MainWindow w)
    {
        while (true)
        {
            try
            {
                await using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                                                              PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await s.WaitForConnectionAsync();
                using var r = new StreamReader(s, Encoding.UTF8);
                string path = (await r.ReadToEndAsync()).Trim();
                await w.Dispatcher.InvokeAsync(() => w.HandleExternalOpenAsync(path)).Task.Unwrap();
            }
            catch { await Task.Delay(500); }
        }
    }
}
