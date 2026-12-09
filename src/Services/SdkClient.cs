using System.Net;
using System.Text;
using System.Text.Json;
using Momoko.Launcher.Core;

namespace Momoko.Launcher.Services;

// 游戏服务器 SDK 的登录：用 Momoko 启动票据换游戏会话（POST /passport/ticket-login {ticket}，Momoko 约定的接口）；
// 开发版还能用游戏账号密码直接登录（POST /account/login，只有以 -tags dev 编译的游戏服务器提供）。
// 回包由游戏自己定义，启动器不解读：顶层的字符串、数字与布尔字段原样交给游戏的 Hook（SdkSession）。出错时回 {error:{message}}。
internal sealed class SdkClient:IDisposable
{
    private const int FieldLimit=4096;
    private readonly HttpClient http=new(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(20)};

    public Task<SdkSession> TicketLoginAsync(string origin,string ticket,CancellationToken cancellation)
        =>PostAsync(origin,"/passport/ticket-login",JsonSerializer.Serialize(new SdkTicketRequest(ticket),LauncherJson.Default.SdkTicketRequest),cancellation);

#if DEV
    public Task<SdkSession> PasswordLoginAsync(string origin,string account,string password,CancellationToken cancellation)
        =>PostAsync(origin,"/account/login",JsonSerializer.Serialize(new SdkPasswordRequest(account,password),LauncherJson.Default.SdkPasswordRequest),cancellation);
#endif

    private async Task<SdkSession> PostAsync(string origin,string path,string body,CancellationToken cancellation)
    {
        using var content=new StringContent(body,Encoding.UTF8,"application/json");
        HttpResponseMessage response;
        try{response=await http.PostAsync(origin.TrimEnd('/')+path,content,cancellation);}
        catch(HttpRequestException error){throw new SdkException("无法连接游戏服务器："+error.Message);}
        catch(TaskCanceledException) when(!cancellation.IsCancellationRequested){throw new SdkException("连接游戏服务器超时。");}
        using(response)
        {
            var text=await response.Content.ReadAsStringAsync(cancellation);
            if(!response.IsSuccessStatusCode)throw SdkException.From(response.StatusCode,text);
            var fields=new Dictionary<string,string>(StringComparer.Ordinal);
            try
            {
                using var document=JsonDocument.Parse(text);
                if(document.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("游戏服务器返回了无法识别的内容。");
                foreach(var item in document.RootElement.EnumerateObject())
                {
                    var value=item.Value.ValueKind switch
                    {
                        JsonValueKind.String=>item.Value.GetString(),
                        JsonValueKind.Number=>item.Value.GetRawText(),
                        JsonValueKind.True=>"true",
                        JsonValueKind.False=>"false",
                        _=>null
                    };
                    if(value is null||value.Length==0)continue;
                    if(value.Length>=FieldLimit||value.Any(char.IsControl)||item.Name.Length is 0 or >64||!item.Name.All(char.IsAsciiLetterOrDigit))
                        throw new InvalidDataException("游戏服务器返回的会话字段无效："+item.Name);
                    fields[item.Name]=value;
                }
            }
            catch(JsonException){throw new InvalidDataException("游戏服务器返回了无法识别的内容。");}
            return new SdkSession(fields);
        }
    }

    public void Dispose()=>http.Dispose();
}

// 游戏服务器登录回包的顶层字段（字段名 → 值）。
internal sealed record SdkSession(IReadOnlyDictionary<string,string> Fields)
{
    public string? this[string name]=>Fields.TryGetValue(name,out var value)?value:null;
}

internal sealed class SdkException(string message):Exception(message)
{
    public static SdkException From(HttpStatusCode status,string body)
    {
        var code="";
        try{code=JsonSerializer.Deserialize(body,LauncherJson.Default.SdkErrorReply)?.Error?.Message??"";}
        catch(JsonException){}
        return new SdkException(code switch
        {
            "INVALID_TICKET"=>"登录游戏失败，请稍后再试。",
            "PLAYER_NOT_FOUND"=>"游戏服务器上找不到这个游戏账号。",
            "account banned"=>"这个游戏账号处于封禁期。",
            "invalid account or password"=>"游戏账号或密码不正确。",
            ""=>$"游戏服务器返回错误（HTTP {(int)status}）。",
            _=>"游戏服务器返回错误："+code
        });
    }
}

internal sealed record SdkTicketRequest(string Ticket);
#if DEV
internal sealed record SdkPasswordRequest(string Account,string Password);
#endif
internal sealed record SdkErrorReply(SdkErrorBody? Error);
internal sealed record SdkErrorBody(string? Message);
