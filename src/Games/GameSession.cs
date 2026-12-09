using System.Text;
using System.Text.Json;
using Momoko.Launcher.Core;

namespace Momoko.Launcher.Games;

// data\games\<游戏>\session.json：启动游戏前写入，游戏目录里的程序都退出、清理完成后删除。还在就说明那次启动没清理完
// （启动器异常退出时，下次打开先等游戏退出再清理）。清理只做三件事：删除 proxy 放进游戏目录的文件；删除 Hook 的 DLL 登记要删的文件
// （启动上下文 MOMOKO_CLEANUP 指向的清单 cleanup.txt，一行一个绝对路径，UTF-8）；删除这次的 Hook 文件目录 data\run\<会话>\。
internal static class GameSession
{
    private static string MarkerPath(string game)=>Path.Combine(AppPaths.GameData(game),"session.json");
    public static string CleanupList(string game)=>Path.Combine(AppPaths.GameData(game),"cleanup.txt");

    public static SessionMarker? Pending(string game)
    {
        var marker=MarkerPath(game);
        if(!File.Exists(marker))return null;
        SessionMarker? record;
        try{record=JsonSerializer.Deserialize(File.ReadAllText(marker),LauncherJson.Default.SessionMarker);}
        catch(JsonException error){throw new InvalidDataException("启动会话记录无效："+marker,error);}
        if(string.IsNullOrWhiteSpace(record?.GamePath)||string.IsNullOrWhiteSpace(record.HookDirectory))
            throw new InvalidDataException("启动会话记录不完整："+marker);
        return record;
    }

    // 有没清理完的会话的游戏。
    public static IEnumerable<string> PendingGames()=>Directory.Exists(AppPaths.Games)
        ?Directory.EnumerateDirectories(AppPaths.Games).Where(folder=>File.Exists(Path.Combine(folder,"session.json"))).Select(Path.GetFileName).OfType<string>()
        :[];

    public static void Begin(string game,SessionMarker record)
    {
        var marker=MarkerPath(game);
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.Delete(CleanupList(game));
        var temporary=marker+".tmp";
        File.WriteAllText(temporary,JsonSerializer.Serialize(record,LauncherJson.Default.SessionMarker));
        File.Move(temporary,marker,true);
    }

    public static IReadOnlyList<string> Cleanup(string game)
    {
        var record=Pending(game);
        if(record is null)return [];
        var running=GameFolder.RunningProgram(record.GamePath);
        if(running is not null)throw new InvalidOperationException("游戏目录中的程序仍在运行，退出后才能清理启动残留："+running);
        var report=new List<string>();
        if(record.Proxy is not null)report.Add(ProxyInjector.Uninstall(game,record.Proxy));
        var list=CleanupList(game);
        if(File.Exists(list))
        {
            foreach(var line in File.ReadAllLines(list,Encoding.UTF8))
            {
                var path=line.Trim();
                if(path.Length==0)continue;
                if(!Path.IsPathFullyQualified(path)){report.Add("清理清单里的路径不完整，跳过："+path);continue;}
                report.Add(DeleteFile(path)?"已删除："+path:"不存在，无需删除："+path);
            }
            File.Delete(list);
        }
        report.Add(DeleteFolder(record.HookDirectory)?"已删除这次的启动组件文件。":"这次的启动组件文件暂时删不掉，下次打开启动器时再删："+record.HookDirectory);
        File.Delete(MarkerPath(game));
        return report;
    }

    // 删除 data\run 下不属于任何未清理会话的目录（上次没删掉的）。
    public static void SweepRuns()
    {
        if(!Directory.Exists(AppPaths.Runs))return;
        var kept=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var game in PendingGames())
        {
            try{if(Pending(game) is {} record)kept.Add(Path.GetFullPath(record.HookDirectory));}
            catch(InvalidDataException error){LauncherLog.Warn(error.Message);}
        }
        foreach(var folder in Directory.EnumerateDirectories(AppPaths.Runs))
            if(!kept.Contains(Path.GetFullPath(folder)))DeleteFolder(folder);
    }

    private static bool DeleteFolder(string folder)
    {
        try{if(Directory.Exists(folder))Directory.Delete(folder,true);return true;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return false;}
    }

    // 游戏进程退出后文件可能还会被占用片刻。
    private static bool DeleteFile(string path)
    {
        for(var attempt=1;;attempt++)
        {
            try
            {
                if(!File.Exists(path))return false;
                File.SetAttributes(path,FileAttributes.Normal);
                File.Delete(path);
                return true;
            }
            catch(Exception error) when(error is DirectoryNotFoundException){return false;}
            catch(Exception error) when(attempt<10&&error is IOException or UnauthorizedAccessException){Thread.Sleep(500);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {
                throw new IOException("无法删除 "+path+"，请确认游戏已完全退出。"+Environment.NewLine+error.Message,error);
            }
        }
    }
}

// HookDirectory：这次的 Hook 文件目录（data\run\<会话>\）；Proxy：proxy 放进游戏目录的文件，remote 时为 null。
internal sealed record SessionMarker(string GamePath,string HookDirectory,string? Proxy);
