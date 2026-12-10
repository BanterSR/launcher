using System.Globalization;
using System.Text.Json;
using Momoko.Launcher.Core;
using Momoko.Launcher.Games;
using Momoko.Launcher.Hooks;
using Momoko.Launcher.Host;
using Momoko.Launcher.Services;

namespace Momoko.Launcher.App;

// Developer-build features. They are compiled only with the DEV symbol
// (dotnet publish -p:Edition=Dev); the user build gets the fixed behaviour in
// the #else branch: the built-in Momoko, server origins from Momoko, passport
// login only, Hook packages from Momoko, no extra arguments. The developer
// build uses a Hook package dragged onto the window (Hooks.LocalHooks) instead
// of Momoko's and shows each package's details. Game settings
// marked developer in game.json (client console, GM panel, ...) are shown by
// the generic settings panel and use their defaults in the user build.
internal sealed partial class LauncherApp
{
#if DEV
    private const string SdkCredential="Momoko.Launcher.Dev/SDK/";
    private readonly Queue<UiLog> developerLog=new();
    private string developerStatus="就绪",developerPid="";

    private string? DeveloperMomoko()=>string.IsNullOrWhiteSpace(settings.Developer.Momoko)?null:settings.Developer.Momoko;

    private void AttachDeveloperLog()
    {
        LauncherLog.Written+=(time,level,text)=>UiDispatcher.Instance.Run(()=>
        {
            var line=new UiLog("log",time.ToString("HH:mm:ss",CultureInfo.InvariantCulture),level.ToString().ToLowerInvariant(),text);
            developerLog.Enqueue(line);
            while(developerLog.Count>400)developerLog.Dequeue();
            window.Post(JsonSerializer.Serialize(line,LauncherJson.Default.UiLog));
        });
    }

    private bool OnDeveloperMessage(string type,JsonElement root)
    {
        switch(type)
        {
            case "dev.replay":
                foreach(var line in developerLog)window.Post(JsonSerializer.Serialize(line,LauncherJson.Default.UiLog));
                return true;
            case "dev.momoko":
                Guard(()=>
                {
                    var value=Text(root,"value").Trim();
                    settings.Developer.Momoko=value.Length==0?null:Origins.Normalize(value,"Momoko 地址");
                    SaveSettings();
                    CancelAuthorization();accessToken=null;refreshToken=null;apps=[];settings.Account=null;settings.Servers=null;
                    foreach(var game in games.Values){game.Package=null;game.Description=null;game.Hook="loading";game.HookError=null;}
                    momoko.SetOrigin(MomokoOrigin);
                    LauncherLog.Write("Momoko 地址："+MomokoOrigin);
                    Run(RestoreAsync);
                });
                return true;
            case "dev.endpoints":
                Guard(()=>
                {
                    var server=DeveloperServerOf(Text(root,"id"));
                    server.Sdk=Optional(Text(root,"sdk"),"SDK 地址");
                    server.Game=Optional(Text(root,"game"),"游戏服务端地址");
                    server.Resource=Optional(Text(root,"resource"),"资源服务器地址");
                    SaveSettings();Publish();
                });
                return true;
            case "dev.loginMethod":
                Guard(()=>
                {
                    var value=Text(root,"value");
                    if(value is not ("passport" or "password"))return;
                    DeveloperServerOf(Text(root,"id")).LoginMethod=value;
                    SaveSettings();Publish();
                });
                return true;
            case "dev.password":
                Guard(()=>
                {
                    var id=Text(root,"id");
                    var account=Text(root,"account").Trim();
                    var password=Text(root,"password");
                    if(account.Length==0||password.Length==0)throw new InvalidDataException("请填写游戏账号和密码。");
                    var endpoints=EndpointsOf(Server(id));
                    CredentialStore.Save(SdkCredential+endpoints.Sdk,account,password,"Momoko 启动器开发版的游戏账号密码");
                    DeveloperServerOf(id).Account=account;
                    SaveSettings();
                    LauncherLog.Write($"已保存 {endpoints.Sdk} 的测试账号 {account}");
                    Publish();
                });
                return true;
            // 拖进窗口的启动组件：按包头里的游戏存下并换上，游戏运行中不换。
            case "dev.hookDrop":
                Guard(()=>
                {
                    var name=Text(root,"name");
                    byte[] data;
                    try{data=Convert.FromBase64String(Text(root,"data"));}
                    catch(FormatException){throw new InvalidDataException(name+" 读不出来。");}
                    var game=HookPackage.Read(HookPackage.LocalId,data).Game;
                    if(games.TryGetValue(game,out var running)&&running.Status!="idle")
                        throw new InvalidOperationException($"{GameTitle(game)} 正在运行，退出游戏后再更新启动组件。");
                    var saved=LocalHooks.Save(data);
                    var state=GameOf(game);
                    state.Local=saved;
                    LauncherLog.Ok($"[{game}] 已换上拖入的启动组件 {name}：{saved.Package.Version}（{saved.Size} 字节，SHA-256 {saved.Sha256}）");
                    Accept(state,saved.Package);
                    if(state.Hook=="ready")Toast("ok",$"{GameTitle(game)} 的启动组件已更新为 {saved.Package.Version}");
                    else Toast("error",$"{GameTitle(game)} 的启动组件已换上，但不能用：{HookMessage(state)}");
                    if(!apps.Any(app=>app.Server.Game==game))LauncherLog.Warn($"[{game}] Momoko 里还没有这个游戏的服务器，包已存下，有服务器后直接用它。");
                    Publish();
                });
                return true;
            // 移除拖入的启动组件，改用 Momoko 下发的。
            case "dev.hookRemove":
            {
                var game=Text(root,"game");
                if(game.Length==0||GameOf(game).Status!="idle")return true;
                Guard(()=>
                {
                    LocalHooks.Remove(game);
                    LauncherLog.Write($"[{game}] 已移除拖入的启动组件，改用 Momoko 下发的。");
                });
                var state=GameOf(game);
                state.Package=null;state.Description=null;state.Local=null;state.Hook="loading";state.HookError=null;
                Run(()=>LoadHookAsync(game));
                return true;
            }
            case "dev.hookFolder":
                HostWindow.OpenFolder(AppPaths.DevHooks);
                return true;
            case "dev.args":
                settings.Developer.Arguments=Text(root,"value");
                SaveSettings();Publish();
                return true;
            case "dev.loginOnly":
            {
                var id=Text(root,"id");
                Run(()=>LaunchAsync(id,false));
                return true;
            }
            case "dev.cancel":
                operation?.Cancel();
                return true;
        }
        return false;
    }

    private static string? Optional(string value,string field)=>string.IsNullOrWhiteSpace(value)?null:Origins.Normalize(value,field);

    private DeveloperServer DeveloperServerOf(string id)
    {
        if(string.IsNullOrEmpty(id))throw new InvalidOperationException("缺少服务器 ID。");
        if(!settings.Developer.Servers.TryGetValue(id,out var server))settings.Developer.Servers[id]=server=new DeveloperServer();
        return server;
    }

    private GameEndpoints DeveloperEndpoints(string id,GameEndpoints endpoints)
    {
        if(!settings.Developer.Servers.TryGetValue(id,out var server))return endpoints;
        return new GameEndpoints(server.Sdk??endpoints.Sdk,server.Game??endpoints.Game,server.Resource??endpoints.Resource);
    }

    // 这个游戏拖入的本地包（每次重新读文件，内容没变时仍给原来的包）；没有时为 null，用 Momoko 下发的。
    private static HookPackage? DeveloperHook(GameState game)
    {
        var local=LocalHooks.Read(game.Id);
        if(local is null){game.Local=null;return null;}
        if(game.Local?.Sha256==local.Sha256&&game.Package?.Id==HookPackage.LocalId)return game.Package;
        game.Local=local;
        return local.Package;
    }

    private string GameTitle(string game)=>apps.FirstOrDefault(app=>app.Server.Game==game) is {} server?TitleOf(server):game;

    // 这台服务器的登录方式设为“账号密码（测试）”：启动器登录的游戏用保存的账号密码登录 SDK，
    // 在游戏内登录的游戏不接管登录，由游戏自己的 SDK 弹窗输入账号密码。两种都不经过 Momoko。
    private bool DeveloperPasswordLogin(MomokoLaunchServer server)=>
        settings.Developer.Servers.TryGetValue(server.Server.Id,out var developer)&&developer.LoginMethod=="password";

    private async Task<SdkSession?> DeveloperSessionAsync(MomokoLaunchServer server,GameEndpoints endpoints,CancellationToken cancellation)
    {
        if(!DeveloperPasswordLogin(server))return null;
        var stored=CredentialStore.Load(SdkCredential+endpoints.Sdk)
            ?? throw new InvalidOperationException("开发版：请先在设置里保存这台服务器的游戏账号和密码。");
        LauncherLog.Write($"[{server.Server.Game}] 正在用游戏账号密码登录 SDK… {endpoints.Sdk} 账号={stored.UserName}");
        return await sdk.PasswordLoginAsync(endpoints.Sdk,stored.UserName,stored.Secret,cancellation);
    }

    private void SetDeveloperStatus(string status,string pid){developerStatus=status;developerPid=pid;}

    private UiDeveloper DeveloperState()=>new(MomokoOrigin,builtInMomoko,settings.Developer.Arguments,developerStatus,developerPid);

    private UiEndpoints DeveloperEndpointsState(MomokoLaunchServer server)
    {
        var effective=EndpointsOf(server);
        return new UiEndpoints(effective.Sdk,effective.Game,effective.Resource,server.Endpoints.Sdk,server.Endpoints.Game,server.Endpoints.Resource);
    }

    private UiDeveloperServer DeveloperServerState(MomokoLaunchServer server,GameState game)
    {
        settings.Developer.Servers.TryGetValue(server.Server.Id,out var developer);
        // 只有启动器登录的游戏保存测试账号。
        var saved=false;
        if(game.Description?.SignIn=="launcher")
        {
            try{saved=CredentialStore.Load(SdkCredential+EndpointsOf(server).Sdk) is not null;}
            catch(Exception error){LauncherLog.Warn("读取测试账号失败："+error.Message);}
        }
        return new UiDeveloperServer(developer?.LoginMethod??"passport",developer?.Account??"",saved,game.Description?.Endpoints??["sdk"],
            HookState(game));
    }

    // 开发面板里这个游戏启动组件的详情。
    private static UiDeveloperHook HookState(GameState game)
    {
        var package=game.Package;
        if(package is null)return new UiDeveloperHook("","","","",0,"","",[],"","","",[],0,0);
        var local=package.Id==HookPackage.LocalId?game.Local:null;
        var description=game.Description;
        return new UiDeveloperHook(local is null?"momoko":"local",package.Version,package.Id,package.Client,
            local?.Size??package.Files.Sum(file=>(long)file.Data.Length),local?.Sha256??"",
            local?.SavedAt.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)??"",
            package.Files.Select(file=>new UiHookFile(file.Name,file.Data.Length)).ToArray(),
            description?.SignIn??"",description is null?"":description.Inject.Method+" · "+description.Inject.File,
            description?.Executable.Name??"",description?.Endpoints??[],description?.Settings.Length??0,
            description?.Settings.Count(item=>item.Developer)??0);
    }

    private IReadOnlyList<string> LaunchArguments()=>settings.Developer.Arguments.Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
#else
    private static string? DeveloperMomoko()=>null;
    private static void AttachDeveloperLog(){}
    private static bool OnDeveloperMessage(string type,JsonElement root)=>false;
    private static GameEndpoints DeveloperEndpoints(string id,GameEndpoints endpoints)=>endpoints;
    private static HookPackage? DeveloperHook(GameState game)=>null;
    private static bool DeveloperPasswordLogin(MomokoLaunchServer server)=>false;
    private static Task<SdkSession?> DeveloperSessionAsync(MomokoLaunchServer server,GameEndpoints endpoints,CancellationToken cancellation)
        =>Task.FromResult<SdkSession?>(null);
    private static void SetDeveloperStatus(string status,string pid){}
    private static UiDeveloper? DeveloperState()=>null;
    private static UiEndpoints? DeveloperEndpointsState(MomokoLaunchServer server)=>null;
    private static UiDeveloperServer? DeveloperServerState(MomokoLaunchServer server,GameState game)=>null;
    private static IReadOnlyList<string> LaunchArguments()=>[];
#endif
}
