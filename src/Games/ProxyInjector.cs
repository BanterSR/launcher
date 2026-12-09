using System.Security.Cryptography;
using System.Text.Json;
using Momoko.Launcher.Core;

namespace Momoko.Launcher.Games;

// inject.method = proxy：Hook 的 DLL 只在一次启动期间放在游戏程序旁（游戏按名字加载它，如 version.dll）。
// 旁边的安装记录 <文件>.momoko.json 写着 SHA-256 与游戏，用来区分其他加载器放的同名文件：那些文件不覆盖、不删除。
internal static class ProxyInjector
{
    private static string Marker(string target)=>target+".momoko.json";
    private static string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexStringLower(SHA256.HashData(file));}

    private static ProxyRecord? Record(string marker)
    {
        if(!File.Exists(marker))return null;
        try{return JsonSerializer.Deserialize(File.ReadAllText(marker),LauncherJson.Default.ProxyRecord);}
        catch(JsonException){return null;}
    }

    public static string Target(string gamePath,string file)=>Path.Combine(Path.GetDirectoryName(Path.GetFullPath(gamePath))!,file);

    public static void Install(string game,string target,ReadOnlyMemory<byte> data)
    {
        var marker=Marker(target);
        var expected=Convert.ToHexStringLower(SHA256.HashData(data.Span));
        if(File.Exists(target))
        {
            var actual=Hash(target);
            var old=Record(marker);
            if(actual!=expected&&(old?.Game!=game||old.Sha256!=actual))
                throw new IOException($"游戏目录已有其他 {Path.GetFileName(target)}，未覆盖。请先处理与其他加载器的冲突："+target);
        }
        var temporary=target+".momoko-new";
        try{File.WriteAllBytes(temporary,data.ToArray());File.Move(temporary,target,true);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {throw new IOException($"无法放入 {Path.GetFileName(target)}，请确认游戏目录可写且游戏已关闭。"+Environment.NewLine+error.Message,error);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
        File.WriteAllText(marker,JsonSerializer.Serialize(new ProxyRecord(expected,game),LauncherJson.Default.ProxyRecord));
    }

    // 与安装记录一致（属于这个游戏的启动器放的）才删除。
    public static string Uninstall(string game,string target)
    {
        var marker=Marker(target);
        File.Delete(target+".momoko-new");
        string result;
        if(!File.Exists(target))result="游戏目录里已经没有 "+target;
        else
        {
            var record=Record(marker);
            if(record?.Game==game&&record.Sha256==Hash(target))
            {
                try{File.Delete(target);}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException)
                {throw new IOException("无法删除游戏目录里的 "+target+"，请确认游戏已完全退出。"+Environment.NewLine+error.Message,error);}
                result="已删除启动器放入的 "+target;
            }
            else result="游戏目录里的 "+target+" 不是启动器放入的，保留不动";
        }
        File.Delete(marker);
        return result;
    }
}

internal sealed record ProxyRecord(string Sha256,string Game);
