using System.Globalization;
using System.Text.Json;
using Momoko.Launcher.Core;
using Momoko.Launcher.Games;
using Momoko.Launcher.Hooks;
using Momoko.Launcher.Host;
using Momoko.Launcher.Services;

namespace Momoko.Launcher.App;

// 游戏：每个游戏的 Hook 包（从 Momoko 取，解密后只在内存里）、设置面板、开始游戏与退出后的清理。启动器里没有任何游戏的代码：
// 怎么启动、有哪些设置都照 Hook 包的 game.json（Hooks.GameDescription），游戏专用的逻辑在 Hook 的 DLL 里。
internal sealed partial class LauncherApp
{
    private sealed class GameState(string id)
    {
        public string Id { get; }=id;
        // loading、ready、unsupported、outdated、behind、locked、failed（UiHook）
        public string Hook="loading";
        public string? HookError;
        public HookPackage? Package;
        // 只在 Hook 为 ready 时有。
        public GameDescription? Description;
        public bool Loading;
        // idle、launching、running、cleaning
        public string Status="idle";
        public string? ServerId;
        public bool Watching;
        public GamePipe? Pipe;
    }

    private readonly Dictionary<string,GameState> games=new(StringComparer.Ordinal);

    private GameState GameOf(string id)
    {
        if(!games.TryGetValue(id,out var game))games[id]=game=new GameState(id);
        return game;
    }

    // 有游戏在启动、运行或清理，或者正在进行一项操作（启动、导入）。
    private bool GamesBusy=>operation is not null||games.Values.Any(game=>game.Status!="idle");

    private MomokoLaunchServer Server(string id)=>apps.FirstOrDefault(app=>app.Server.Id==id)
        ?? throw new InvalidOperationException("找不到这台游戏服务器，请刷新列表。");

    // 通行证能不能用这台服务器：仅邀请、又没接受过邀请时不能申请启动票据，也取不到 Hook 包。
    private static void RequireAccess(MomokoLaunchServer server)
    {
        if(server.Access=="no_access")throw new InvalidOperationException("这台服务器要接受邀请才能玩，请先在通行证网页输入邀请码。");
    }

    // 玩家看到的能否启动：没权限 no_access，服务器还没准备好 unavailable（不说缺什么），否则 ok。
    private static string AccessOf(MomokoLaunchServer server)=>server.Access is "no_access"?"no_access":server.Ready?"ok":"unavailable";

    private GameEndpoints EndpointsOf(MomokoLaunchServer server)=>
        DeveloperEndpoints(server.Server.Id,new GameEndpoints(server.Endpoints.Sdk,server.Endpoints.Game,server.Endpoints.Resource));

    // launcher 启动器登录后启动；gamePassport 游戏在登录界面经游戏通道用通行证登录；game 开发版“账号密码（测试）”，游戏用自己的 SDK 弹窗。
    private string LoginOf(MomokoLaunchServer server,GameDescription description)
    {
        if(description.SignIn=="launcher")return "launcher";
        return DeveloperPasswordLogin(server)?"game":"gamePassport";
    }

    private bool CanLaunch(MomokoLaunchServer server)
    {
        var game=GameOf(server.Server.Game);
        return operation is null&&game.Status=="idle"&&game.Hook=="ready"&&(AccessOf(server)=="ok"||DeveloperPasswordLogin(server));
    }

    // ---------------------------------------------------------------- Hook packages

    // 列表里每个游戏取一次；版本没变的不重新下载、不重新申请密钥。
    private void LoadHooks()
    {
        foreach(var id in apps.Select(app=>app.Server.Game).Distinct().ToArray())Run(()=>LoadHookAsync(id));
    }

    private async Task LoadHookAsync(string id)
    {
        var game=GameOf(id);
        if(game.Loading)return;
        game.Loading=true;
        if(game.Package is null){game.Hook="loading";game.HookError=null;}
        Publish();
        try
        {
            if(DeveloperHook(id) is {} local)
            {
                Accept(game,HookStore.ReadLocal(local));
                return;
            }
            var server=HookServer(id);
            if(server is null)
            {
                game.Package=null;game.Description=null;game.Hook="locked";
                return;
            }
            var access=await AccessAsync(CancellationToken.None);
            var current=await hooks.CurrentAsync(access,server.Server.Id,CancellationToken.None);
            if(game.Package?.Id==current.Id)return;
            Accept(game,await hooks.AcquireAsync(access,server.Server.Id,id,current,CancellationToken.None));
        }
        catch(MomokoException error) when(error.Code=="CLIENT_HOOK_NOT_FOUND")
        {
            game.Package=null;game.Description=null;game.Hook="unsupported";game.HookError=null;
            LauncherLog.Write($"[{id}] Momoko 上没有这个游戏的 Windows 启动组件。");
        }
        catch(Exception error) when(error is MomokoException{Unauthorized:false} or MomokoUnavailableException or InvalidDataException
            or IOException or UnauthorizedAccessException)
        {
            LauncherLog.Error($"[{id}] 准备启动组件失败："+error.Message);
            if(game.Hook!="ready"){game.Hook="failed";game.HookError=error.Message;}
        }
        finally
        {
            game.Loading=false;
            Publish();
        }
    }

    // 取 Hook 包用的服务器：能玩的那些里，选中的优先。
    private MomokoLaunchServer? HookServer(string game)
    {
        var candidates=apps.Where(app=>app.Server.Game==game&&app.Access!="no_access").ToArray();
        return candidates.FirstOrDefault(app=>app.Server.Id==settings.Selected)??candidates.FirstOrDefault();
    }

    // 解密后的包：客户端版本号与启动器一致才读 game.json。包不能用时抛出，原来的包保持不变。
    private static void Accept(GameState game,HookPackage package)
    {
        if(package.Game!=game.Id||package.Platform!=HookContract.Platform)
            throw new InvalidDataException($"启动组件不是这个游戏的 Windows 版（{package.Game} / {package.Platform}）。");
        if(package.Client!=HookContract.Client)
        {
            game.Package=package;game.Description=null;game.HookError=null;
            game.Hook=package.Client>HookContract.Client?"outdated":"behind";
            LauncherLog.Warn($"[{game.Id}] 启动组件 {package.Version} 对应的启动器客户端版本号是 {package.Client}，这个启动器是 {HookContract.Client}。");
            return;
        }
        var description=GameDescription.Read(package);
        game.Package=package;game.Description=description;game.HookError=null;
        game.Hook="ready";
        LauncherLog.Ok($"[{game.Id}] 启动组件已就绪：{package.Version}（{package.Id}）");
    }

    private static string? HookMessage(GameState game)=>game.Hook switch
    {
        "unsupported"=>"这个游戏暂不支持用启动器启动。",
        "outdated"=>"启动器版本过旧，更新启动器后才能开始这个游戏。",
        "behind"=>"这个游戏还没适配当前版本的启动器，请稍后再试。",
        "locked"=>"接受邀请后才能开始这个游戏。",
        "failed"=>game.HookError,
        _=>null
    };

    // 每次开始游戏都重新申请密钥、在内存里解密，版本变了就换成新的；开发版的本地包每次重新读。
    private async Task<HookPackage> LaunchPackageAsync(GameState game,MomokoLaunchServer server,CancellationToken cancellation)
    {
        HookPackage package;
        if(DeveloperHook(game.Id) is {} local)package=HookStore.ReadLocal(local);
        else
        {
            var source=server.Access!="no_access"?server:HookServer(game.Id)
                ?? throw new InvalidOperationException("这台服务器要接受邀请才能玩，请先在通行证网页输入邀请码。");
            package=await hooks.AcquireAsync(await AccessAsync(cancellation),source.Server.Id,game.Id,null,cancellation);
        }
        if(package.Id!=game.Package?.Id||package.Id=="local")Accept(game,package);
        if(game.Hook!="ready")throw new InvalidOperationException(HookMessage(game)??"启动组件不可用。");
        return package;
    }

    // ---------------------------------------------------------------- launch

    private async Task LaunchAsync(string id,bool startGame)
    {
        if(operation is not null)return;
        var server=Server(id);
        var game=GameOf(server.Server.Game);
        if(game.Status!="idle")throw new InvalidOperationException("游戏正在运行或清理中，请等游戏退出。");
        var description=game.Description??throw new InvalidOperationException(HookMessage(game)??"启动组件还没准备好，请稍后再试。");
        if(startGame)description.CheckExecutable(ExecutableOf(game.Id,description));
        if(!startGame&&description.SignIn!="launcher")throw new InvalidOperationException("这个游戏在游戏内登录，没有单独的登录步骤。");
        operation=new CancellationTokenSource();
        var cancellation=operation.Token;
        game.Status="launching";game.ServerId=id;
        SetDeveloperStatus(startGame?"正在启动…":"正在登录…","");
        Publish();
        GamePipe? pipe=null;
        try
        {
            var package=await LaunchPackageAsync(game,server,cancellation);
            description=game.Description!;
            var executable=ExecutableOf(game.Id,description);
            if(startGame)description.CheckExecutable(executable);
            var login=LoginOf(server,description);
            if(login=="gamePassport"||(login=="launcher"&&!DeveloperPasswordLogin(server)))RequireAccess(server);
            var endpoints=EndpointsOf(server);
            var (values,imports)=LaunchSettings(game.Id,description);
            SdkSession? session=null;
            if(login=="launcher")
            {
                session=await SessionAsync(server,endpoints,cancellation);
                LauncherLog.Ok($"[{game.Id}] 游戏服务器登录成功"+(session["playerId"] is {} player?"：玩家 "+player:"。"));
                if(!startGame){SetDeveloperStatus("登录成功","");return;}
            }
            else if(login=="game")LauncherLog.Write($"[{game.Id}] 开发版账号密码（测试）：启动后在游戏的 SDK 登录弹窗输入账号密码。");
            else LauncherLog.Write($"[{game.Id}] 游戏内通行证登录：启动后在游戏的登录界面登录，在浏览器中授权。");
            if(login!="game")pipe=new GamePipe(game.Id,login=="gamePassport"?InGameLogin(server,endpoints):null,OpenMomokoPage);
            var launch=new GameLaunch(game.Id,package,description,executable,endpoints,session,values,imports,pipe?.Name,LaunchArguments());
            var pid=await Task.Run(()=>GameLauncher.Start(launch,line=>LauncherLog.Write($"[{launch.Game}] {line}"),cancellation),cancellation);
            if(pipe is not null)
            {
                pipe.Serve(pid);
                game.Pipe=pipe;
                pipe=null;
            }
            game.Status="running";
            SetDeveloperStatus("游戏运行中",pid.ToString(CultureInfo.InvariantCulture));
            LauncherLog.Ok($"[{game.Id}] 游戏已启动，PID={pid}");
        }
        catch(OperationCanceledException) when(cancellation.IsCancellationRequested)
        {
            LauncherLog.Warn("已取消当前操作。");
            SetDeveloperStatus("已取消","");
        }
        catch
        {
            SetDeveloperStatus("操作失败","");
            throw;
        }
        finally
        {
            pipe?.Dispose();
            operation?.Dispose();operation=null;
            if(game.Status=="launching"){game.Status="idle";game.ServerId=null;}
            WatchCleanup(game.Id);
            Publish();
        }
    }

    private async Task<SdkSession> SessionAsync(MomokoLaunchServer server,GameEndpoints endpoints,CancellationToken cancellation)
    {
        var developerSession=await DeveloperSessionAsync(server,endpoints,cancellation);
        if(developerSession is not null)return developerSession;
        LauncherLog.Write($"[{server.Server.Game}] 正在申请启动票据… 服务器 {server.Server.Id}");
        var ticket=await momoko.TicketAsync(await AccessAsync(cancellation),server.Server.Id,cancellation);
        LauncherLog.Write($"[{server.Server.Game}] 正在用启动票据登录游戏服务器… {endpoints.Sdk}");
        return await sdk.TicketLoginAsync(endpoints.Sdk,ticket.Ticket,cancellation);
    }

    // 游戏内通行证登录：浏览器单点授权得到这台服务器的启动票据，再由启动器用票据登录游戏服务器，回包交给游戏。
    private GamePipe.LoginHandler InGameLogin(MomokoLaunchServer server,GameEndpoints endpoints)
    {
        var game=server.Server.Game;
        var passport=new InGamePassport(momoko,server.Server.Id,game,settings.DeviceId+"-"+game,DeviceName,InGameCredentialOf(game));
        return async (showPage,cancellation)=>
        {
            var ticket=await passport.AuthorizeTicketAsync(showPage,cancellation);
            LauncherLog.Write($"[{game}] 正在用启动票据登录游戏服务器… {endpoints.Sdk}");
            return await sdk.TicketLoginAsync(endpoints.Sdk,ticket,cancellation);
        };
    }

    // 游戏要打开的页面：只打开 Momoko 自己的地址。回失败原因或 null。
    private string? OpenMomokoPage(string page)
    {
        if(!Uri.TryCreate(page,UriKind.Absolute,out var uri)||!momoko.OwnsPage(uri))return "只能打开 Momoko 的页面。";
        UiDispatcher.Instance.Run(()=>HostWindow.OpenExternal(uri.AbsoluteUri));
        LauncherLog.Write("已在浏览器中打开 Momoko 页面："+uri.AbsoluteUri);
        return null;
    }

    // 启动器打开时：删掉上次没删掉的 Hook 文件目录，接着等上次没清理完的游戏退出。
    private void ResumeSessions()
    {
        try{GameSession.SweepRuns();}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){LauncherLog.Warn("删除旧的启动组件文件失败："+error.Message);}
        foreach(var id in GameSession.PendingGames())WatchCleanup(id);
    }

    // 启动之后（以及打开启动器时有没清理完的会话）：等游戏目录里的程序都退出，然后清理。
    private async void WatchCleanup(string id)
    {
        var game=GameOf(id);
        if(game.Watching)return;
        SessionMarker? marker;
        try{marker=GameSession.Pending(id);}
        catch(Exception error){Report(error);return;}
        if(marker is null)return;
        game.Watching=true;
        try
        {
            while(await Task.Run(()=>GameFolder.Running(marker.GamePath)))
            {
                if(game.Status!="running"){game.Status="running";Publish();}
                await Task.Delay(1000);
            }
            game.Status="cleaning";Publish();
            game.Pipe?.Dispose();game.Pipe=null;
            var report=await Task.Run(()=>GameSession.Cleanup(id));
            foreach(var line in report)LauncherLog.Write($"[{id}] {line}");
            LauncherLog.Ok($"[{id}] 游戏已退出，启动残留已清理。");
            SetDeveloperStatus("游戏已退出 · 残留已清理","");
        }
        catch(Exception error){Report(error);}
        finally
        {
            game.Watching=false;game.Status="idle";game.ServerId=null;
            game.Pipe?.Dispose();game.Pipe=null;
            Publish();
            if(closing)TryClose();
        }
    }

    // ---------------------------------------------------------------- game settings

    private string ExecutableOf(string id,GameDescription description)=>settings.Game(id).Executable??description.Executable.Default??"";

    private void BrowseExecutable(string id)
    {
        var description=GameOf(id).Description??throw new InvalidOperationException("启动组件还没准备好，请稍后再试。");
        var name=description.Executable.Name;
        var path=Dialogs.OpenFile(window.Handle,"选择 "+name,ExecutableOf(id,description),$"游戏程序 ({name})",name);
        if(path is null)return;
        description.CheckExecutable(path);
        settings.Game(id).Executable=Path.GetFullPath(path);
        SaveSettings();
        LauncherLog.Write($"[{id}] 游戏程序：{settings.Game(id).Executable}");
        Publish();
    }

    // 保存过、类型也对就用保存的值，否则用 game.json 的默认值；用户版里开发项总是默认值。
    private JsonElement SettingValue(string id,GameSetting item)
    {
        if(item.Developer&&!Developer)return item.Default;
        if(!settings.Game(id).Values.TryGetValue(item.Id!,out var value))return item.Default;
        var same=item.Type=="toggle"?value.ValueKind is JsonValueKind.True or JsonValueKind.False:value.ValueKind==JsonValueKind.String;
        return same?value:item.Default;
    }

    // 开关要的导入还没做时不能打开。
    private static string? Disabled(string id,GameDescription description,GameSetting item)=>
        item.Requires is {} requires&&GameImport.Current(id,requires) is null?"先导入"+description.Setting(requires)!.Label:null;

    // 设置在开始游戏时读取，游戏运行时不能改。
    private void SetGameSetting(string id,string itemId,JsonElement value)
    {
        var game=GameOf(id);
        var description=game.Description??throw new InvalidOperationException("启动组件还没准备好，请稍后再试。");
        var item=description.Setting(itemId)??throw new InvalidOperationException("找不到这个设置项。");
        if(item.Developer&&!Developer)return;
        if(game.Status!="idle")throw new InvalidOperationException("游戏运行中不能更改设置，请先退出游戏。");
        string shown;
        switch(item.Type)
        {
            case "toggle" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                if(value.GetBoolean()&&Disabled(id,description,item) is {} reason)throw new InvalidOperationException(reason+"。");
                shown=value.GetBoolean()?"开启":"关闭";
                break;
            case "text" when value.ValueKind==JsonValueKind.String:
                shown=value.GetString()!.Trim();
                value=JsonSerializer.SerializeToElement(shown,LauncherJson.Default.String);
                break;
            default:
                return;
        }
        settings.Game(id).Values[item.Id!]=value.Clone();
        SaveSettings();
        LauncherLog.Write($"[{id}] {item.Label}：{shown}");
        Publish();
    }

    private async Task ImportAsync(string id,string itemId)
    {
        var game=GameOf(id);
        var description=game.Description??throw new InvalidOperationException("启动组件还没准备好，请稍后再试。");
        var item=description.Setting(itemId);
        if(item?.Type!="import"||(item.Developer&&!Developer))throw new InvalidOperationException("找不到这个设置项。");
        if(game.Status!="idle")throw new InvalidOperationException("游戏运行中不能导入，请先退出游戏。");
        if(operation is not null)return;
        var path=Dialogs.OpenFile(window.Handle,item.File!.Title,"",item.File.Description,item.File.Pattern);
        if(path is null)return;
        operation=new CancellationTokenSource();
        var cancellation=operation.Token;
        Publish();
        try
        {
            LauncherLog.Write($"[{id}] 正在导入{item.Label}：{path}");
            var info=await Task.Run(()=>GameImport.Import(id,item,path,line=>LauncherLog.Write($"[{id}] {line}"),cancellation),cancellation);
            LauncherLog.Ok($"[{id}] {item.Label}导入完成：{info.Files} 个文件，忽略 {info.Ignored} 个");
            if(item.Enables is not null)
            {
                settings.Game(id).Values[item.Enables]=JsonSerializer.SerializeToElement(true,LauncherJson.Default.Boolean);
                SaveSettings();
            }
            Toast("ok",$"{item.Label}已导入（{info.Files} 个文件）。");
        }
        finally
        {
            operation?.Dispose();operation=null;
            Publish();
        }
    }

    // 开始游戏时交给游戏的设置值与已导入的目录。打开了、但要的导入还没做的开关不能启动。
    private (Dictionary<string,string> Values,Dictionary<string,string> Imports) LaunchSettings(string id,GameDescription description)
    {
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        var imports=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var item in description.Settings)
        {
            switch(item.Type)
            {
                case "toggle":
                    var on=SettingValue(id,item).GetBoolean();
                    if(on&&Disabled(id,description,item) is {} reason)throw new InvalidOperationException($"{item.Label}：{reason}，或在设置里关闭它。");
                    values[item.Id!]=on?"1":"0";
                    break;
                case "text":
                    values[item.Id!]=SettingValue(id,item).GetString()??"";
                    break;
                case "import":
                    if(GameImport.Current(id,item.Id!) is not null)imports[item.Id!]=GameImport.DirectoryOf(id,item.Id!);
                    break;
            }
        }
        return (values,imports);
    }

    // ---------------------------------------------------------------- state

    private UiServer ServerState(MomokoLaunchServer server)
    {
        var game=GameOf(server.Server.Game);
        var status=game.Status=="idle"||game.ServerId is null||game.ServerId==server.Server.Id?game.Status:"busy";
        var account=server.Account;
        var background=MediaCache.Local(server.Server.AppBackground);
        return new UiServer(server.Server.Id,server.Server.Name,game.Id,TitleOf(server),
            MediaCache.Local(server.Server.AppIcon)??"",background??"",MediaCache.IsVideo(background),server.Server.State,server.Server.Online,
            account is null?null:new UiPlayer(account.PlayerId,account.DisplayId??"",account.Nickname??"",account.Account??"",account.Level,
                LocalTime(server.LastLaunchAt)),
            AccessOf(server),status,new UiHook(game.Hook,HookMessage(game)),SetupState(server,game),
            DeveloperEndpointsState(server),DeveloperServerState(server,game));
    }

    private UiSetup? SetupState(MomokoLaunchServer server,GameState game)
    {
        var description=game.Description;
        if(description is null)return null;
        var executable=ExecutableOf(game.Id,description);
        var valid=true;
        try{description.CheckExecutable(executable);}catch(Exception){valid=false;}
        var items=description.Settings.Where(item=>Developer||!item.Developer).Select(item=>item.Type switch
        {
            "import"=>new UiSetting(item.Id!,item.Type,item.Section!,item.Label!,ImportText(game.Id,item.Id!),item.Developer,null,item.Button,null),
            _=>new UiSetting(item.Id!,item.Type!,item.Section!,item.Label!,item.Hint,item.Developer,SettingValue(game.Id,item),null,
                item.Type=="toggle"?Disabled(game.Id,description,item):null)
        }).ToArray();
        return new UiSetup(LoginOf(server,description),description.CleansGameFolder,new UiExecutable(executable,valid,description.Executable.Name),items);
    }

    private static string ImportText(string game,string id)=>GameImport.Current(game,id) is {} info
        ?$"{info.Source} · {(info.Version.Length>0?info.Version+" · ":"")}{info.Files} 个文件 · {info.ImportedAt.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)} 导入"
        :"还没有导入";
}
