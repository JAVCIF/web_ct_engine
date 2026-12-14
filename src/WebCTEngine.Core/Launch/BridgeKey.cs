using System.Security.Cryptography;

namespace WebCTEngine.Core.Launch;

/// <summary>
/// Clave de los puentes (Ren'Py / RGSS). Se genera una vez por usuario en
/// %APPDATA%\WebCTEngine\bridge.key, se escribe en el puente al preparar el juego y
/// va en cada petición: el puente ignora a cualquier programa que no la tenga.
/// </summary>
public static class BridgeKey
{
    private static readonly Lazy<string> _key = new(Load);
    public static string Value => _key.Value;

    private static string Load()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WebCTEngine");
        string file = Path.Combine(dir, "bridge.key");
        try
        {
            if (File.Exists(file))
            {
                var k = File.ReadAllText(file).Trim();
                if (k.Length == 64 && k.All(Uri.IsHexDigit)) return k;
            }
            Directory.CreateDirectory(dir);
        }
        catch { }
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        try { File.WriteAllText(file, key); } catch { }
        return key;
    }
}
