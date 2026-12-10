namespace Momoko.Launcher.Core;

// The launcher ships as one executable; everything it writes lives next to it,
// so the folder can be moved or copied as a whole:
//   data\settings.json, data\webview2\, data\media\ (cached game icons and
//   backgrounds), data\hooks\<game>\ (the encrypted Hook package of the current
//   version), data\dev-hooks\<game>.mhook (developer build: the package dragged
//   onto the window), data\run\<session>\ (the decrypted package files while a game
//   runs), data\games\<game>\ (session marker, imported files) and log\.
internal static class AppPaths
{
    public static readonly string Base=AppContext.BaseDirectory;
    public static readonly string Data=Path.Combine(Base,"data");
    public static readonly string WebView=Path.Combine(Data,"webview2");
    public static readonly string Media=Path.Combine(Data,"media");
    public static readonly string Hooks=Path.Combine(Data,"hooks");
    public static readonly string DevHooks=Path.Combine(Data,"dev-hooks");
    public static readonly string Runs=Path.Combine(Data,"run");
    public static readonly string Games=Path.Combine(Data,"games");
    public static readonly string Settings=Path.Combine(Data,"settings.json");
    public static readonly string Logs=Path.Combine(Base,"log");

    public static string GameData(string id)=>Path.Combine(Games,id);
    public static string HookCache(string id)=>Path.Combine(Hooks,id);
}
