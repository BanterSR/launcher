using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Momoko.Launcher.Hooks;

// 解密后的 Hook 包（格式与 Momoko 的 pkg/clientpack 相同）：
//   4 字节   魔数 MHK1
//   4 字节   头部长度 N（小端无符号）
//   N 字节   头部 JSON：game、platform、client（对应的游戏客户端版本，如 1.1.12）、version，以及 files（每个文件的 name 与 size，按存放顺序）
//   其余     各文件的原始字节，按 files 的顺序首尾相接
// Id 是 Momoko 上这个版本的 id；开发版拖入的本地包为 LocalId。
internal sealed class HookPackage
{
    public const string Magic="MHK1";
    public const string LocalId="local";
    private const int MaxFiles=256;
    private const int MaxHeader=64<<10;
    public const int MaxSize=128<<20;
    private static readonly HashSet<string> HeaderFields=new(StringComparer.Ordinal){"game","platform","client","version","files"};

    public string Id { get; }
    public string Game { get; }
    public string Platform { get; }
    // 对应的游戏客户端版本（游戏自己的版本号）。启动器不知道玩家装的游戏是哪个版本，只显示，不比较。
    public string Client { get; }
    public string Version { get; }
    public IReadOnlyList<(string Name,ReadOnlyMemory<byte> Data)> Files { get; }

    private HookPackage(string id,string game,string platform,string client,string version,List<(string,ReadOnlyMemory<byte>)> files)
    {
        Id=id;Game=game;Platform=platform;Client=client;Version=version;Files=files;
    }

    public ReadOnlyMemory<byte>? File(string name)
    {
        foreach(var file in Files)if(file.Name==name)return file.Data;
        return null;
    }

    public static HookPackage Read(string id,byte[] data)
    {
        if(data.Length>MaxSize)throw Invalid("超过 128 MB");
        if(data.Length<8||Encoding.ASCII.GetString(data,0,4)!=Magic)throw Invalid("不是启动组件");
        var length=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if(length==0||length>MaxHeader||8+length>data.Length)throw Invalid("头部长度不对");
        string game,platform,version,client;
        var entries=new List<(string Name,long Size)>();
        try
        {
            using var header=JsonDocument.Parse(data.AsMemory(8,(int)length));
            var root=header.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Any(item=>!HeaderFields.Contains(item.Name)))throw Invalid("头部字段不对");
            game=root.GetProperty("game").GetString()??"";
            platform=root.GetProperty("platform").GetString()??"";
            client=root.GetProperty("client").GetString()??"";
            version=root.GetProperty("version").GetString()??"";
            foreach(var file in root.GetProperty("files").EnumerateArray())
                entries.Add((file.GetProperty("name").GetString()??"",file.GetProperty("size").GetInt64()));
        }
        catch(Exception error) when(error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {throw Invalid("头部读不出");}
        if(game.Length==0||game.Length>32||!game.All(c=>c is >='a' and <='z' or >='0' and <='9' or '_' or '-'))throw Invalid("游戏 ID 不对");
        if(platform is not ("windows" or "android"))throw Invalid("平台不对");
        if(client.Length is 0 or >32||!char.IsAsciiLetterOrDigit(client[0])||!client.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-'))
            throw Invalid("游戏客户端版本不对");
        if(version.Length==0||version.Length>64||version.Trim()!=version)throw Invalid("版本号不对");
        if(entries.Count is 0 or >MaxFiles)throw Invalid("文件数不对");
        var offset=8L+length;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new List<(string,ReadOnlyMemory<byte>)>(entries.Count);
        foreach(var (name,size) in entries)
        {
            if(!ValidName(name)||!seen.Add(name))throw Invalid("文件名不对："+name);
            if(size<0||size>data.Length-offset)throw Invalid(name+" 的长度不对");
            files.Add((name,data.AsMemory((int)offset,(int)size)));
            offset+=size;
        }
        if(offset!=data.Length)throw Invalid("文件长度之和与包的大小对不上");
        return new HookPackage(id,game,platform,client,version,files);
    }

    // 相对路径，/ 分隔，没有 . 与 ..、控制字符和 Windows 文件名里不能用的字符。
    private static bool ValidName(string name)=>name.Length is >0 and <=255&&!name.StartsWith('/')&&
        name.IndexOfAny(['\\',':','*','?','"','<','>','|'])<0&&!name.Any(c=>c<0x20||c==0x7f)&&
        name.Split('/').All(part=>part.Length>0&&part is not ("." or ".."));

    // 把文件写到 directory（游戏运行期间用，退出后删除）。
    public void Extract(string directory,IReadOnlyCollection<string> skip)
    {
        var root=Path.GetFullPath(directory)+Path.DirectorySeparatorChar;
        foreach(var (name,data) in Files)
        {
            if(skip.Contains(name))continue;
            var target=Path.GetFullPath(Path.Combine(root,name.Replace('/',Path.DirectorySeparatorChar)));
            if(!target.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw Invalid("文件名不对："+name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            System.IO.File.WriteAllBytes(target,data.ToArray());
        }
    }

    private static InvalidDataException Invalid(string reason)=>new("启动组件无效："+reason+"。");
}
