using System.Text.Json;
using System.Text.RegularExpressions;
using Momoko.Launcher.Core;

namespace Momoko.Launcher.Hooks;

// Hook 包里的 game.json：这个游戏怎么启动、设置面板有哪些项。启动器只照它做通用的事（检查游戏程序、注入、登录、
// 交启动上下文、导入文件、退出后清理），游戏专用的逻辑都在 Hook 的 DLL 里。格式属于启动器与 Hook 包的约定（HookContract）。
//
// executable  游戏程序：name 文件名，default 缺省路径，requires 同目录下必须有的文件（/ 分隔的相对路径）
// inject      method：proxy 把 file 放到游戏程序旁，退出后删除；remote 挂起创建游戏进程，加载 file 后调用它的导出函数
//             initialize（返回 1 为成功）再恢复主线程
// signIn      launcher 启动前由启动器登录游戏服务器；game 游戏在自己的登录界面经游戏通道请启动器登录
// endpoints   用到的服务器地址：sdk（必有）、game、resource；开发版只显示与覆盖这些
// arguments   游戏的命令行参数；environment 额外的环境变量。两者都可用占位符：{nonce}（每次启动一个随机值）、{playerLog}、
//             {sdk}、{game}、{resource}，signIn 为 launcher 时还有 {session.字段}（游戏服务器登录回包的字段）
// settings    设置面板的项，按 section 分组：
//             toggle 开关（default 为 true / false；requires 指向一个 import、folder 或 file 项，没导入或没选好时不能打开）
//             text   文本（default 为字符串）
//             folder 选择文件夹（title 对话框标题，缺省为 label；值为完整路径，default 为空串）
//             file   选择文件（file 选择文件对话框的 title、description、pattern；值为完整路径，default 为空串）
//             select 下拉选择（options 为 {value, label} 列表；default 为其中一个 value）
//             number 数字（min、max，step 缺省为 1；default 为范围内、按 step 对齐的数）
//             import 导入压缩包（button 按钮文字；file 选择文件对话框的 title、description、pattern；include 要的文件，
//                    / 分隔，* 匹配一段里的任意字符，** 匹配任意层目录；enables 导入后打开的开关）
//             developer 为 true 的项只在开发版显示，用户版总用默认值
//             不认识的 type（更新的启动器才有的控件）不算错：这一项显示「需要更新启动器」，不交给游戏，要它的开关不能打开
internal sealed record GameDescription
{
    public const string FileName="game.json";
    private static readonly Regex Placeholder=new(@"\{([^{}]*)\}",RegexOptions.CultureInvariant);
    private static readonly Regex SettingId=new("^[a-z][a-z0-9_]{0,31}$",RegexOptions.CultureInvariant);
    private static readonly Regex VariableName=new("^[A-Za-z_][A-Za-z0-9_]{0,63}$",RegexOptions.CultureInvariant);

    public GameExecutable Executable { get; set; }=null!;
    public GameInjection Inject { get; set; }=null!;
    public string SignIn { get; set; }="";
    public string[] Endpoints { get; set; }=[];
    public string[] Arguments { get; set; }=[];
    public Dictionary<string,string> Environment { get; set; }=new();
    public GameSetting[] Settings { get; set; }=[];

    // 放进游戏目录的文件退出后要删除。
    public bool CleansGameFolder=>Inject.Method=="proxy";

    public GameSetting? Setting(string id)=>Settings.FirstOrDefault(item=>item.Id==id);

    public static GameDescription Read(HookPackage package)
    {
        var data=package.File(FileName)??throw Invalid("缺少 "+FileName);
        GameDescription? description;
        try{description=JsonSerializer.Deserialize(data.Span,LauncherJson.Default.GameDescription);}
        catch(JsonException error){throw Invalid(FileName+" 读不出："+error.Message);}
        if(description is null)throw Invalid(FileName+" 是空的");
        description.Check(package);
        return description;
    }

    private void Check(HookPackage package)
    {
        if(Executable is null||string.IsNullOrWhiteSpace(Executable.Name)||Executable.Name!=Path.GetFileName(Executable.Name)||
            !Executable.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw Invalid("executable.name 不对");
        if(Executable.Default is not null&&Executable.Default.Length>0&&!Path.IsPathFullyQualified(Executable.Default))throw Invalid("executable.default 不是完整路径");
        foreach(var file in Executable.Requires??[])
            if(file.Length==0||file.Split('/').Any(part=>part.Length==0||part is "." or "..")||file.IndexOfAny([':','\\'])>=0)throw Invalid("executable.requires 不对："+file);
        if(Inject is null||Inject.Method is not ("proxy" or "remote"))throw Invalid("inject.method 只能是 proxy 或 remote");
        if(string.IsNullOrEmpty(Inject.File)||Inject.File.Contains('/')||package.File(Inject.File) is null)throw Invalid("inject.file 不在包里");
        if(Inject.Method=="remote"&&string.IsNullOrEmpty(Inject.Initialize))throw Invalid("remote 注入要写 inject.initialize");
        if(SignIn is not ("launcher" or "game"))throw Invalid("signIn 只能是 launcher 或 game");
        if(!Endpoints.Contains("sdk")||Endpoints.Any(item=>item is not ("sdk" or "game" or "resource"))||Endpoints.Distinct().Count()!=Endpoints.Length)
            throw Invalid("endpoints 只能是 sdk、game、resource，且要有 sdk");
        foreach(var argument in Arguments)CheckTemplate(argument);
        foreach(var (name,value) in Environment)
        {
            if(!VariableName.IsMatch(name)||name.StartsWith("MOMOKO_",StringComparison.OrdinalIgnoreCase))throw Invalid("environment 的变量名不对："+name);
            CheckTemplate(value);
        }
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in Settings)
        {
            if(item is null||!SettingId.IsMatch(item.Id??"")||!ids.Add(item.Id!))throw Invalid("设置项的 id 不对或重复："+item?.Id);
            if(string.IsNullOrWhiteSpace(item.Label)||string.IsNullOrWhiteSpace(item.Section)||string.IsNullOrWhiteSpace(item.Type))
                throw Invalid(item.Id+" 缺少 type、label 或 section");
            switch(item.Type)
            {
                case "toggle":
                    if(item.Default.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw Invalid(item.Id+" 的 default 要是 true 或 false");
                    break;
                case "text":
                    if(item.Default.ValueKind!=JsonValueKind.String)throw Invalid(item.Id+" 的 default 要是字符串");
                    break;
                case "folder":
                    if(item.Default.ValueKind!=JsonValueKind.String||item.Default.GetString()!.Length>0)throw Invalid(item.Id+" 的 default 要是空串");
                    break;
                case "file":
                    if(item.Default.ValueKind!=JsonValueKind.String||item.Default.GetString()!.Length>0)throw Invalid(item.Id+" 的 default 要是空串");
                    if(item.File is null||string.IsNullOrWhiteSpace(item.File.Title)||string.IsNullOrWhiteSpace(item.File.Description)||
                        string.IsNullOrWhiteSpace(item.File.Pattern))throw Invalid(item.Id+" 缺少 file 的 title、description 或 pattern");
                    break;
                case "select":
                    if(item.Options is not {Length:>0}||item.Options.Any(option=>option is null||string.IsNullOrEmpty(option.Value)||string.IsNullOrWhiteSpace(option.Label))||
                        item.Options.Select(option=>option.Value).Distinct(StringComparer.Ordinal).Count()!=item.Options.Length)
                        throw Invalid(item.Id+" 的 options 要有 value、label 且 value 不重复");
                    if(item.Default.ValueKind!=JsonValueKind.String||!item.HasOption(item.Default.GetString()!))throw Invalid(item.Id+" 的 default 要是 options 里的 value");
                    break;
                case "number":
                    if(item.Min is not {} min||item.Max is not {} max||!double.IsFinite(min)||!double.IsFinite(max)||min>max||
                        item.Step is {} step&&(!double.IsFinite(step)||step<=0))throw Invalid(item.Id+" 的 min、max、step 不对");
                    if(item.Default.ValueKind!=JsonValueKind.Number||!item.Accepts(item.Default.GetDouble()))throw Invalid(item.Id+" 的 default 要是范围内、按 step 对齐的数");
                    break;
                case "import":
                    if(string.IsNullOrWhiteSpace(item.Button)||item.File is null||string.IsNullOrWhiteSpace(item.File.Pattern)||item.Include is not {Length:>0})
                        throw Invalid(item.Id+" 缺少 button、file 或 include");
                    foreach(var pattern in item.Include)
                        if(pattern.Length==0||pattern.Split('/').Any(part=>part.Length==0||part is "." or ".."))throw Invalid(item.Id+" 的 include 不对："+pattern);
                    break;
                default:
                    break;
            }
        }
        foreach(var item in Settings)
        {
            if(item.Requires is not null&&(item.Type!="toggle"||Setting(item.Requires) is not {} required||
                    required.Known&&required.Type is not ("import" or "folder" or "file")))
                throw Invalid(item.Id+" 的 requires 要指向 import、folder 或 file 项");
            if(item.Enables is not null&&(item.Type!="import"||Setting(item.Enables)?.Type!="toggle"))throw Invalid(item.Id+" 的 enables 要指向开关");
        }
    }

    private void CheckTemplate(string value)
    {
        foreach(Match match in Placeholder.Matches(value))
        {
            var name=match.Groups[1].Value;
            var known=name is "nonce" or "playerLog" or "sdk" or "game" or "resource"||
                (SignIn=="launcher"&&name.StartsWith("session.",StringComparison.Ordinal)&&name.Length>8&&name[8..].All(char.IsAsciiLetterOrDigit));
            if(!known)throw Invalid("不认识的占位符："+match.Value);
        }
    }

    // 玩家选的游戏程序是否就是 game.json 写的那个，同目录要有的文件是否齐全。
    public void CheckExecutable(string path)
    {
        if(!string.Equals(Path.GetFileName(path),Executable.Name,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择游戏目录里的 "+Executable.Name+"。");
        if(!File.Exists(path))throw new FileNotFoundException("找不到游戏程序。",path);
        var folder=Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach(var file in Executable.Requires??[])
            if(!File.Exists(Path.Combine(folder,file.Replace('/',Path.DirectorySeparatorChar))))
                throw new InvalidDataException($"所选目录不是完整的游戏目录（缺少 {file.Replace('/','\\')}）。");
    }

    private static InvalidDataException Invalid(string reason)=>new("启动组件的游戏说明无效："+reason+"。");
}

internal sealed record GameExecutable(string Name,string Default,string[]? Requires);

internal sealed record GameInjection(string Method,string File,string? Initialize);

internal sealed record GameSetting
{
    public string? Id { get; init; }
    public string? Type { get; init; }
    public string? Section { get; init; }
    public string? Label { get; init; }
    public string? Hint { get; init; }
    public JsonElement Default { get; init; }
    public bool Developer { get; init; }
    public string? Requires { get; init; }
    public string? Button { get; init; }
    public GameFile? File { get; init; }
    public string[]? Include { get; init; }
    public string? Enables { get; init; }
    public string? Title { get; init; }
    public GameOption[]? Options { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }

    // 这个启动器认识的控件；不认识的见 GameDescription 的说明。
    public bool Known=>Type is "toggle" or "text" or "folder" or "file" or "select" or "number" or "import";

    public bool HasOption(string value)=>Options?.Any(option=>option.Value==value)==true;

    // number：在 min–max 之内，且与 min 相差 step 的整数倍（容许浮点误差）。
    public bool Accepts(double value)
    {
        if(Min is not {} min||Max is not {} max||!double.IsFinite(value)||value<min||value>max)return false;
        var steps=(value-min)/(Step??1);
        return Math.Abs(steps-Math.Round(steps))<1e-9;
    }
}

internal sealed record GameFile(string Title,string Description,string Pattern);

internal sealed record GameOption(string Value,string Label);
