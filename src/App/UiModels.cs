using System.Text.Json;

namespace Momoko.Launcher.App;

// Messages the host posts to ui/app.js. One "state" message carries the whole
// view model; the UI renders from it and sends actions back.
internal sealed record UiState(
    string Type,
    string Edition,
    string Theme,
    string Phase,
    string Momoko,
    UiAccount? Account,
    UiLogin Login,
    UiServer[] Servers,
    string? Selected,
    string? Notice,
    UiUpdate Update,
    UiWindow Window,
    UiDeveloper? Developer);

// Version: this build's version. Enabled: this build checks GitHub releases.
// Latest/Page/Notes: a newer release, its page and release notes, null when
// there is none. Installable: the release has a launcher executable with a
// SHA-256 digest. Installing/Progress: a one-click update in progress and its
// download percent (-1 when none). Blocked: why updating must wait.
internal sealed record UiUpdate(string Version,bool Enabled,bool Checking,string? Latest,string? Page,string? Notes,
    bool Installable,bool Installing,int Progress,string? Blocked,string? Error);

// Window behavior: CloseAction is "ask", "tray" or "exit".
internal sealed record UiWindow(string CloseAction);

// A message without data: "update.prompt" opens the update dialog,
// "close.ask" asks what closing the window should do.
internal sealed record UiSignal(string Type);

// Passport card: Joined is a local date (yyyy-MM-dd), LastLogin a local time
// (yyyy-MM-dd HH:mm); empty when Momoko reports none.
internal sealed record UiAccount(string Name,string Username,string Initial,string Avatar,string Email,bool EmailVerified,
    bool TotpEnabled,string Joined,string LastLogin);

// Code: the user code of a browser authorization in progress.
internal sealed record UiLogin(bool Busy,string? Code,string? Error);

// Title is the game name Momoko reports for the server (game id when unknown).
// Icon and Background are the cached files of the links Momoko hands out
// (https://media.momoko.example/...), empty until downloaded or when not set.
// Access: ok, no_access (invite-only, no accepted invite), banned (the passport is banned from the server; Ban says
// until when and why) or unavailable.
// Status: idle, launching, running, cleaning, or busy (another server of the
// same game runs). Hook: the game's Hook package; Setup: what its game.json
// describes, null until the package is ready.
internal sealed record UiServer(
    string Id,
    string Name,
    string Game,
    string Title,
    string Icon,
    string Background,
    bool BackgroundVideo,
    string? State,
    int Online,
    UiPlayer? Player,
    string Access,
    string? Ban,
    string Status,
    UiHook Hook,
    UiSetup? Setup,
    UiEndpoints? Endpoints,
    UiDeveloperServer? Developer);

// The passport user's account on a server, as the game reports it (created
// on the first ticket login). LastLaunch is a local time, empty when unknown.
internal sealed record UiPlayer(string Id,string DisplayId,string Nickname,string Account,int Level,string LastLaunch);

// State: loading, ready, unsupported (no Windows Hook package), locked (no
// server of the game can be played) or failed.
// Message: what to tell the player, null when ready or loading.
internal sealed record UiHook(string State,string? Message);

// Login: launcher (the launcher signs in before starting), gamePassport (the
// game signs in on its login screen through the launcher) or game (developer
// build test password: the game's own SDK panel, no passport).
// CleansGameFolder: files put into the game folder are removed after exit.
internal sealed record UiSetup(string Login,bool CleansGameFolder,UiExecutable Executable,UiSetting[] Settings);

internal sealed record UiExecutable(string Path,bool Valid,string Name);

// A settings item from game.json. Value: true/false for a toggle, a number for
// a number item, a string for text, folder, file and select items (a folder or
// file path is empty until chosen), null for an import or a type this launcher
// does not know (Hint then says the launcher needs updating). Hint: the item's hint,
// or for an import what is imported. Disabled: why a toggle cannot be turned on
// now. Missing: a chosen folder or file no longer exists. Options: a select
// item's choices; Min/Max/Step: a number item's range.
internal sealed record UiSetting(string Id,string Type,string Section,string Label,string? Hint,bool Developer,JsonElement? Value,
    string? Button,string? Disabled,bool Missing,UiOption[]? Options,double? Min,double? Max,double? Step);

internal sealed record UiOption(string Value,string Label);

internal sealed record UiEndpoints(string Sdk,string Game,string Resource,string MomokoSdk,string MomokoGame,string MomokoResource);

// UsedEndpoints: the server origins the game uses ("sdk", "game", "resource"),
// the only ones the developer build shows and overrides. Hook: the game's Hook
// package.
internal sealed record UiDeveloperServer(string LoginMethod,string Account,bool PasswordSaved,string[] UsedEndpoints,UiDeveloperHook Hook);

// The Hook package the developer build uses for a game. Source: local (dragged
// onto the window, used instead of Momoko's), momoko, or empty when there is
// none. Client: the game client version the package is for. Size: the package file (local) or its files together (momoko).
// Sha256 and SavedAt only for a local package. The rest comes from game.json
// and is empty while the package cannot be used.
internal sealed record UiDeveloperHook(string Source,string Version,string Id,string Client,long Size,string Sha256,
    string SavedAt,UiHookFile[] Files,string SignIn,string Inject,string Executable,string[] Endpoints,int Settings,int DeveloperSettings);

internal sealed record UiHookFile(string Name,long Size);

internal sealed record UiDeveloper(string Momoko,string ConfigMomoko,string Arguments,string Status,string Pid);

internal sealed record UiLog(string Type,string Time,string Level,string Text);

internal sealed record UiToast(string Type,string Kind,string Text);
