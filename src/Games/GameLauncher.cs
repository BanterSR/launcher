using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Momoko.Launcher.Core;
using Momoko.Launcher.Hooks;
using Momoko.Launcher.Services;

namespace Momoko.Launcher.Games;

// 启动一次游戏，所有游戏都一样，按 game.json 做：把 Hook 包的文件放进 data\run\<会话>\，写会话标记（GameSession），
// 按 inject 放代理 DLL 或挂起注入，带着启动上下文与 game.json 的参数、环境变量启动游戏。启动上下文是这些环境变量：
//   MOMOKO_LAUNCH            上下文版本（HookContract.Context）
//   MOMOKO_GAME              游戏 ID
//   MOMOKO_SDK_ORIGIN、MOMOKO_GAME_ORIGIN、MOMOKO_RESOURCE_ORIGIN
//                            game.json 的 endpoints 里有、且这台服务器有的地址（没有资源服务器地址时用官方资源）
//   MOMOKO_GAME_DIRECTORY    游戏目录
//   MOMOKO_HOOK_DIRECTORY    这次的 Hook 文件目录（包里除 game.json 外的文件，游戏退出后删除）
//   MOMOKO_DATA_DIRECTORY    这个游戏的数据目录 data\games\<游戏>\
//   MOMOKO_LOG_DIRECTORY     日志目录 log\
//   MOMOKO_PLAYER_LOG        这次的 Unity 日志路径（占位符 {playerLog}）
//   MOMOKO_CLEANUP           清理清单：DLL 把游戏退出后要删的文件写进去，一行一个绝对路径（GameSession）
//   MOMOKO_PIPE              游戏通道的管道名（GamePipe），没有通道时不设
//   MOMOKO_SESSION_<字段>    signIn 为 launcher 时游戏服务器登录回包的顶层字段，字段名转成大写加下划线（idToken → ID_TOKEN）
//   MOMOKO_SETTING_<ID>      设置项的值，ID 为大写：开关 1 / 0，数字为十进制，文本、文件夹、文件、下拉原样（空的不设）
//   MOMOKO_IMPORT_<ID>       已导入的 import 项的目录
internal static partial class GameLauncher
{
    private const int ValueLimit=32767;

    [GeneratedRegex(@"\{([^{}]*)\}",RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    public static int Start(GameLaunch launch,Action<string> log,CancellationToken cancellation)
    {
        var description=launch.Description;
        var path=Path.GetFullPath(launch.Executable);
        var folder=Path.GetDirectoryName(path)!;
        var running=GameFolder.RunningProgram(path);
        if(running is not null)throw new InvalidOperationException("游戏目录中的程序正在运行："+running+"。请先关闭它，再从启动器启动。");
        var run=Path.Combine(AppPaths.Runs,Guid.NewGuid().ToString("N"));
        var data=AppPaths.GameData(launch.Game);
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(AppPaths.Logs);
        var playerLog=Path.Combine(AppPaths.Logs,$"client-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");

        var values=new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["nonce"]=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            ["playerLog"]=playerLog,
            ["sdk"]=launch.Endpoints.Sdk,
            ["game"]=launch.Endpoints.Game,
            ["resource"]=launch.Endpoints.Resource
        };
        var start=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=folder};
        void Put(string name,string value)
        {
            if(value.Contains('\0')||value.Length>=ValueLimit)throw new InvalidDataException("启动上下文的值无效："+name);
            start.Environment[name]=value;
        }
        Put("MOMOKO_LAUNCH",HookContract.Context);
        Put("MOMOKO_GAME",launch.Game);
        foreach(var (name,origin) in new[]{("sdk",launch.Endpoints.Sdk),("game",launch.Endpoints.Game),("resource",launch.Endpoints.Resource)})
            if(description.Endpoints.Contains(name)&&origin.Length>0)Put("MOMOKO_"+name.ToUpperInvariant()+"_ORIGIN",origin);
        Put("MOMOKO_GAME_DIRECTORY",folder);
        Put("MOMOKO_HOOK_DIRECTORY",run);
        Put("MOMOKO_DATA_DIRECTORY",data);
        Put("MOMOKO_LOG_DIRECTORY",AppPaths.Logs);
        Put("MOMOKO_PLAYER_LOG",playerLog);
        Put("MOMOKO_CLEANUP",GameSession.CleanupList(launch.Game));
        if(launch.Pipe is not null)Put("MOMOKO_PIPE",launch.Pipe);
        foreach(var (name,value) in launch.Session?.Fields??new Dictionary<string,string>())
        {
            Put("MOMOKO_SESSION_"+UpperSnake(name),value);
            values["session."+name]=value;
        }
        foreach(var (id,value) in launch.Settings)if(value.Length>0)Put("MOMOKO_SETTING_"+id.ToUpperInvariant(),value);
        foreach(var (id,directory) in launch.Imports)Put("MOMOKO_IMPORT_"+id.ToUpperInvariant(),directory);
        foreach(var (name,value) in description.Environment)Put(name,Expand(value,values));
        foreach(var argument in description.Arguments)start.ArgumentList.Add(Expand(argument,values));
        foreach(var argument in launch.Arguments)start.ArgumentList.Add(argument);

        var proxy=description.Inject.Method=="proxy"?ProxyInjector.Target(path,description.Inject.File):null;
        cancellation.ThrowIfCancellationRequested();
        GameSession.Begin(launch.Game,new SessionMarker(path,run,proxy));
        try
        {
            launch.Package.Extract(run,[GameDescription.FileName]);
            cancellation.ThrowIfCancellationRequested();
            int pid;
            if(proxy is not null)
            {
                ProxyInjector.Install(launch.Game,proxy,launch.Package.File(description.Inject.File)!.Value);
                log("已放入 "+proxy);
                using var process=Process.Start(start)??throw new InvalidOperationException("无法启动游戏。");
                pid=process.Id;
            }
            else pid=RemoteInjector.Start(start,Path.Combine(run,description.Inject.File),description.Inject.Initialize!,log,cancellation);
            log("Unity 日志："+playerLog);
            return pid;
        }
        catch
        {
            if(!GameFolder.Running(path))
            {
                try{foreach(var line in GameSession.Cleanup(launch.Game))log(line);}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
                {log("清理这次没成功的启动失败："+error.Message);}
            }
            throw;
        }
    }

    private static string Expand(string template,IReadOnlyDictionary<string,string> values)=>Placeholder().Replace(template,match=>
    {
        var name=match.Groups[1].Value;
        if(values.TryGetValue(name,out var value))return value;
        throw new InvalidDataException(name.StartsWith("session.",StringComparison.Ordinal)
            ?"游戏服务器的登录回包缺少 "+name[8..]+"，请更新游戏服务端。":"启动参数里有不认识的占位符："+match.Value);
    });

    // idToken → ID_TOKEN，publicUserId → PUBLIC_USER_ID。
    public static string UpperSnake(string name)
    {
        var text=new StringBuilder(name.Length+8);
        for(var i=0;i<name.Length;i++)
        {
            var c=name[i];
            if(char.IsAsciiLetterUpper(c)&&i>0&&(char.IsAsciiLetterLower(name[i-1])||char.IsAsciiDigit(name[i-1])))text.Append('_');
            text.Append(char.IsAsciiLetterOrDigit(c)?char.ToUpperInvariant(c):'_');
        }
        return text.ToString();
    }
}

// Settings：设置项 id → 值（开关 1 / 0，文本原样）；Imports：已导入的 import 项 id → 目录；Arguments：开发版额外的启动参数。
internal sealed record GameLaunch(string Game,HookPackage Package,GameDescription Description,string Executable,GameEndpoints Endpoints,
    SdkSession? Session,IReadOnlyDictionary<string,string> Settings,IReadOnlyDictionary<string,string> Imports,string? Pipe,IReadOnlyList<string> Arguments);

// 一台服务器的客户端连接地址：Momoko 下发，开发版可覆盖；Resource 为空时用官方资源。
internal sealed record GameEndpoints(string Sdk,string Game,string Resource);
