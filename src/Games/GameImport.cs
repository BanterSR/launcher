using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Momoko.Launcher.Core;
using Momoko.Launcher.Hooks;

namespace Momoko.Launcher.Games;

// game.json 的 import 设置项：把玩家选的压缩包里 include 匹配的文件解压到 data\games\<游戏>\<设置项 id>\，最后写 .import.json，
// 所以有 .import.json 就是一次完整的导入。压缩包里的文件可以在任意一层目录下：取最多匹配文件共同所在的那层为根。
// 文件内容由 Hook 的 DLL 读取时检查，这里不检查。
internal static class GameImport
{
    private const string MarkerName=".import.json";
    private const long EntryLimit=512L*1024*1024;
    private const long TotalLimit=4L*1024*1024*1024;

    public static string DirectoryOf(string game,string id)=>Path.Combine(AppPaths.GameData(game),id);

    public static ImportInfo? Current(string game,string id)
    {
        var marker=Path.Combine(DirectoryOf(game,id),MarkerName);
        if(!File.Exists(marker))return null;
        try{return JsonSerializer.Deserialize(File.ReadAllText(marker),LauncherJson.Default.ImportInfo);}
        catch(JsonException){return null;}
    }

    public static ImportInfo Import(string game,GameSetting item,string zipPath,Action<string> log,CancellationToken cancellation)
    {
        var include=item.Include!;
        var target=DirectoryOf(game,item.Id!);
        using var archive=ZipFile.OpenRead(zipPath);
        var root=FindRoot(archive,include)??throw new InvalidDataException("压缩包里没有可导入的文件。");
        log($"压缩包根目录：{(root.Length==0?"/":root)}");
        var staging=target+".importing";
        if(Directory.Exists(staging))Directory.Delete(staging,true);
        Directory.CreateDirectory(staging);
        var stagingRoot=Path.GetFullPath(staging)+Path.DirectorySeparatorChar;
        int files=0,ignored=0;long total=0;
        try
        {
            foreach(var entry in archive.Entries)
            {
                cancellation.ThrowIfCancellationRequested();
                var name=entry.FullName.Replace('\\','/');
                if(name.EndsWith('/'))continue;
                if(!name.StartsWith(root,StringComparison.Ordinal)){ignored++;continue;}
                var relative=name[root.Length..];
                if(!include.Any(pattern=>Matches(pattern,relative))){ignored++;continue;}
                if(relative.Split('/').Any(part=>part.Length==0||part is "." or "..")){ignored++;continue;}
                if(entry.Length>EntryLimit||(total+=entry.Length)>TotalLimit)throw new InvalidDataException("压缩包解压后过大："+relative);
                var path=Path.GetFullPath(Path.Combine(staging,relative.Replace('/',Path.DirectorySeparatorChar)));
                if(!path.StartsWith(stagingRoot,StringComparison.OrdinalIgnoreCase)){ignored++;continue;}
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path,true);
                if(++files%500==0)log($"已导入 {files} 个文件…");
            }
            if(files==0)throw new InvalidDataException("压缩包里没有可导入的文件。");
            var info=new ImportInfo(Path.GetFileName(zipPath),ReadVersion(archive,root),DateTime.Now,files,ignored);
            File.WriteAllText(Path.Combine(staging,MarkerName),JsonSerializer.Serialize(info,LauncherJson.Default.ImportInfo));
            // 先改名：游戏正在用的目录改不了名，原来的导入保持完整。
            var previous=target+".previous";
            if(Directory.Exists(previous))Directory.Delete(previous,true);
            if(Directory.Exists(target))Directory.Move(target,previous);
            Directory.Move(staging,target);
            if(Directory.Exists(previous))Directory.Delete(previous,true);
            return info;
        }
        finally
        {
            if(Directory.Exists(staging))Directory.Delete(staging,true);
        }
    }

    // 每个文件取能让剩下的路径匹配 include 的最短前缀；出现最多的前缀为根，一样多时取短的。
    private static string? FindRoot(ZipArchive archive,string[] include)
    {
        var roots=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var entry in archive.Entries)
        {
            var name=entry.FullName.Replace('\\','/');
            if(name.EndsWith('/'))continue;
            var at=0;
            while(true)
            {
                var rest=name[at..];
                if(include.Any(pattern=>Matches(pattern,rest)))
                {
                    var prefix=name[..at];
                    roots[prefix]=roots.GetValueOrDefault(prefix)+1;
                    break;
                }
                var slash=name.IndexOf('/',at);
                if(slash<0)break;
                at=slash+1;
            }
        }
        return roots.Count==0?null:roots.OrderByDescending(item=>item.Value).ThenBy(item=>item.Key.Length).First().Key;
    }

    // / 分隔；* 匹配一段里的任意字符，** 匹配任意层目录（可以是零层）。
    public static bool Matches(string pattern,string path)=>Matches(pattern.Split('/'),0,path.Split('/'),0);

    private static bool Matches(string[] pattern,int p,string[] path,int s)
    {
        if(p==pattern.Length)return s==path.Length;
        if(pattern[p]=="**")
        {
            for(var skip=s;skip<=path.Length;skip++)if(Matches(pattern,p+1,path,skip))return true;
            return false;
        }
        return s<path.Length&&Segment(pattern[p],path[s])&&Matches(pattern,p+1,path,s+1);
    }

    private static bool Segment(string pattern,string text)
    {
        var parts=pattern.Split('*');
        if(parts.Length==1)return string.Equals(pattern,text,StringComparison.OrdinalIgnoreCase);
        if(!text.StartsWith(parts[0],StringComparison.OrdinalIgnoreCase)||!text.EndsWith(parts[^1],StringComparison.OrdinalIgnoreCase)||
            text.Length<parts[0].Length+parts[^1].Length)return false;
        var at=parts[0].Length;
        var end=text.Length-parts[^1].Length;
        for(var i=1;i<parts.Length-1;i++)
        {
            var found=text.IndexOf(parts[i],at,end-at,StringComparison.OrdinalIgnoreCase);
            if(found<0)return false;
            at=found+parts[i].Length;
        }
        return true;
    }

    // 根目录或它上一层的 version.txt。
    private static string ReadVersion(ZipArchive archive,string root)
    {
        var parent=root.TrimEnd('/');
        parent=parent.Contains('/')?parent[..(parent.LastIndexOf('/')+1)]:"";
        foreach(var candidate in new[]{root+"version.txt",parent+"version.txt"})
        {
            var entry=archive.GetEntry(candidate);
            if(entry is null||entry.Length>256)continue;
            using var reader=new StreamReader(entry.Open(),Encoding.UTF8);
            var text=reader.ReadToEnd().Trim();
            if(text.Length>0)return text;
        }
        return "";
    }
}

internal sealed record ImportInfo(string Source,string Version,DateTime ImportedAt,int Files,int Ignored);
