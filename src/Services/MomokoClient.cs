using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Momoko.Launcher.Core;

namespace Momoko.Launcher.Services;

// Momoko passport first-party API (docs/login-protocol.md sections 1-4) and
// the Windows Hook package (Momoko docs/client-hook.md). Replies use
// {code,message,data}; failures carry an error code (PASSPORT_*, CLIENT_HOOK_*)
// in message. The Hook package download is the raw encrypted bytes.
internal sealed class MomokoClient:IDisposable
{
    private readonly HttpClient http=new(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(20)};
    private readonly HttpClient download=new(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromMinutes(10)};
    public string Origin { get; private set; }

    public MomokoClient(string origin){Origin=origin;}

    public void SetOrigin(string origin){Origin=origin;}

    // Browser authorization (docs/login-protocol.md section 1.1).
    public Task<MomokoClientAuthorization> AuthorizeClientAsync(MomokoClientAuthRequest request,CancellationToken cancellation)
        =>SendAsync("POST","/api/v1/auth/client",null,request,LauncherJson.Default.MomokoClientAuthRequest,
            LauncherJson.Default.MomokoEnvelopeMomokoClientAuthorization,cancellation);

    public Task<MomokoTokens> ClientTokenAsync(string deviceCode,CancellationToken cancellation)
        =>SendAsync("POST","/api/v1/auth/client/token",null,new MomokoClientTokenRequest(deviceCode),LauncherJson.Default.MomokoClientTokenRequest,
            LauncherJson.Default.MomokoEnvelopeMomokoTokens,cancellation);

    public Task<MomokoTokens> RefreshAsync(string refreshToken,CancellationToken cancellation)
        =>SendAsync("POST","/api/v1/auth/refresh",null,new MomokoRefreshRequest(refreshToken),LauncherJson.Default.MomokoRefreshRequest,
            LauncherJson.Default.MomokoEnvelopeMomokoTokens,cancellation);

    public async Task LogoutAsync(string accessToken,CancellationToken cancellation)
        =>await SendAsync("POST","/api/v1/auth/logout",accessToken,new MomokoEmpty(),LauncherJson.Default.MomokoEmpty,
            LauncherJson.Default.MomokoEnvelopeJsonElement,cancellation);

    public Task<MomokoMe> MeAsync(string accessToken,CancellationToken cancellation)
        =>SendAsync<MomokoEmpty,MomokoMe>("GET","/api/v1/me",accessToken,null,null,LauncherJson.Default.MomokoEnvelopeMomokoMe,cancellation);

    // Launch targets are addressed by client app ID (docs/login-protocol.md sections 2-5).
    public Task<MomokoLaunchServers> ServersAsync(string accessToken,CancellationToken cancellation)
        =>SendAsync<MomokoEmpty,MomokoLaunchServers>("GET","/api/v1/launch/servers",accessToken,null,null,
            LauncherJson.Default.MomokoEnvelopeMomokoLaunchServers,cancellation);

    public Task<MomokoTicket> TicketAsync(string accessToken,string serverId,CancellationToken cancellation)
        =>SendAsync("POST","/api/v1/launch/servers/"+Uri.EscapeDataString(serverId)+"/ticket",accessToken,new MomokoEmpty(),
            LauncherJson.Default.MomokoEmpty,LauncherJson.Default.MomokoEnvelopeMomokoTicket,cancellation);

    // The current Hook package of the server's game: version id, size and SHA-256 of the encrypted package, RSA public key.
    public Task<MomokoLaunchHook> LaunchHookAsync(string accessToken,string serverId,string platform,CancellationToken cancellation)
        =>SendAsync<MomokoEmpty,MomokoLaunchHook>("GET",HookPath(serverId,platform),accessToken,null,null,
            LauncherJson.Default.MomokoEnvelopeMomokoLaunchHook,cancellation);

    // The version key, sealed with the session key the request carries (RSA-OAEP with the version's public key).
    public Task<MomokoLaunchHookKey> LaunchHookKeyAsync(string accessToken,string serverId,string platform,string id,string request,CancellationToken cancellation)
        =>SendAsync("POST",HookPath(serverId,platform)+"/"+Uri.EscapeDataString(id)+"/key",accessToken,new MomokoLaunchHookKeyRequest(request),
            LauncherJson.Default.MomokoLaunchHookKeyRequest,LauncherJson.Default.MomokoEnvelopeMomokoLaunchHookKey,cancellation);

    // The encrypted package: at most size bytes.
    public async Task<byte[]> DownloadLaunchHookAsync(string accessToken,string serverId,string platform,string id,long size,CancellationToken cancellation)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,Origin.TrimEnd('/')+HookPath(serverId,platform)+"/"+Uri.EscapeDataString(id));
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",accessToken);
        HttpResponseMessage response;
        try{response=await download.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation);}
        catch(HttpRequestException error){throw new MomokoUnavailableException("无法连接 Momoko 通行证："+error.Message,error);}
        catch(TaskCanceledException error) when(!cancellation.IsCancellationRequested)
        {throw new MomokoUnavailableException("下载启动组件超时。",error);}
        using(response)
        {
            if(!response.IsSuccessStatusCode)throw MomokoException.From(response.StatusCode,await response.Content.ReadAsStringAsync(cancellation));
            await using var stream=await response.Content.ReadAsStreamAsync(cancellation);
            var data=new byte[size];
            var read=0;
            try
            {
                while(read<data.Length)
                {
                    var count=await stream.ReadAsync(data.AsMemory(read),cancellation);
                    if(count==0)break;
                    read+=count;
                }
                if(read==data.Length&&await stream.ReadAsync(new byte[1],cancellation)!=0)read=-1;
            }
            catch(IOException error){throw new MomokoUnavailableException("下载启动组件中断："+error.Message,error);}
            if(read!=data.Length)throw new InvalidDataException("下载的启动组件大小不对，请重试。");
            return data;
        }
    }

    private static string HookPath(string serverId,string platform)=>"/api/v1/launch/servers/"+Uri.EscapeDataString(serverId)+"/hooks/"+platform;

    public string PageUrl(string path)=>Origin.TrimEnd('/')+path;

    // 浏览器授权页：玩家在这里核对 user_code 并授权这台设备。
    public string AuthorizationPage(string userCode)=>PageUrl("/authorize?code="+Uri.EscapeDataString(userCode));

    // Momoko 自己的页面（如付款页）：与通行证地址同源。
    public bool OwnsPage(Uri page)=>page.Scheme is "http" or "https"&&
        string.Equals(page.GetLeftPart(UriPartial.Authority),Origin.TrimEnd('/'),StringComparison.OrdinalIgnoreCase);


    private async Task<TResult> SendAsync<TBody,TResult>(string method,string path,string? accessToken,TBody? body,
        JsonTypeInfo<TBody>? bodyType,JsonTypeInfo<MomokoEnvelope<TResult>> resultType,CancellationToken cancellation)
        where TResult:notnull
    {
        using var request=new HttpRequestMessage(new HttpMethod(method),Origin.TrimEnd('/')+path);
        if(accessToken is not null)request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",accessToken);
        if(body is not null&&bodyType is not null)
            request.Content=new StringContent(JsonSerializer.Serialize(body,bodyType),Encoding.UTF8,"application/json");
        HttpResponseMessage response;
        try{response=await http.SendAsync(request,cancellation);}
        catch(HttpRequestException error){throw new MomokoUnavailableException("无法连接 Momoko 通行证："+error.Message,error);}
        catch(TaskCanceledException error) when(!cancellation.IsCancellationRequested)
        {throw new MomokoUnavailableException("连接 Momoko 通行证超时。",error);}
        using(response)
        {
            var text=await response.Content.ReadAsStringAsync(cancellation);
            if(!response.IsSuccessStatusCode)throw MomokoException.From(response.StatusCode,text);
            MomokoEnvelope<TResult>? envelope;
            try{envelope=JsonSerializer.Deserialize(text,resultType);}
            catch(JsonException error){throw new MomokoUnavailableException("Momoko 通行证返回了无法识别的内容。",error);}
            var data=envelope is null?default:envelope.Data;
            if(data is null)throw new MomokoUnavailableException("Momoko 通行证返回了空数据。");
            return data;
        }
    }

    public void Dispose(){http.Dispose();download.Dispose();}
}

internal class MomokoException(HttpStatusCode status,string code,string message):Exception(message)
{
    public HttpStatusCode Status { get; }=status;
    public string Code { get; }=code;

    public bool Unauthorized=>Status==HttpStatusCode.Unauthorized||Code=="PASSPORT_UNAUTHORIZED";

    public static MomokoException From(HttpStatusCode status,string body)
    {
        var code="";
        try
        {
            var error=JsonSerializer.Deserialize(body,LauncherJson.Default.MomokoError);
            code=error?.Message??"";
        }
        catch(JsonException){}
        return new MomokoException(status,code,Describe(status,code));
    }

    public static string Describe(HttpStatusCode status,string code)=>code switch
    {
        "PASSPORT_AUTH_PENDING"=>"还没有在浏览器中授权。",
        "PASSPORT_AUTH_SLOW_DOWN"=>"授权查询过于频繁。",
        "PASSPORT_AUTH_DENIED"=>"已在浏览器中拒绝授权。",
        "PASSPORT_AUTH_EXPIRED"=>"授权已过期，请重新登录。",
        "PASSPORT_TOO_MANY_REQUESTS"=>"请求过于频繁，请稍后再试。",
        "PASSPORT_ACCOUNT_DISABLED"=>"这个通行证账号已被停用。",
        "PASSPORT_UNAUTHORIZED"=>"登录已失效，请重新登录。",
        "PASSPORT_INVALID_ARGUMENT"=>"请求参数无效。",
        "PASSPORT_GAME_ACCOUNT_REQUIRED"=>"还没有绑定这台服务器的游戏账号。",
        "PASSPORT_SERVER_NOT_FOUND"=>"这台游戏服务器已不存在。",
        "PASSPORT_LAUNCH_NO_ACCESS"=>"这台服务器要接受邀请才能玩。",
        "PASSPORT_LAUNCH_BANNED"=>"你被禁止使用这台服务器。",
        "PASSPORT_SERVER_NOT_BINDABLE"=>"这台服务器暂不开放绑定。",
        "PASSPORT_BIND_UNSUPPORTED"=>"这台服务器不支持绑定游戏账号。",
        "PASSPORT_ALREADY_LINKED"=>"这台服务器上已经绑定了游戏账号。",
        "PASSPORT_GAME_ACCOUNT_TAKEN"=>"这个游戏账号已被其他通行证绑定。",
        "PASSPORT_BIND_COOLDOWN"=>"刚解绑过这台服务器的账号，冷却期内只能重新绑定原账号。",
        "PASSPORT_GAME_CREDENTIALS_INVALID"=>"游戏账号或密码不正确。",
        "PASSPORT_BIND_TOO_MANY_ATTEMPTS"=>"绑定尝试次数过多，请稍后再试。",
        "PASSPORT_GAME_UNAVAILABLE"=>"这台服务器暂时无法启动，请稍后再试。",
        "PASSPORT_GAME_PLAYER_NOT_FOUND"=>"游戏账号不存在。",
        "CLIENT_HOOK_NOT_FOUND"=>"这个游戏暂不支持用启动器启动。",
        "CLIENT_HOOK_KEY_REQUEST_INVALID"=>"启动组件校验失败，请稍后再试。",
        "CLIENT_HOOK_PLATFORM_INVALID"=>"Momoko 不提供这个平台的启动组件。",
        ""=>$"Momoko 通行证返回错误（HTTP {(int)status}）。",
        _=>$"Momoko 通行证返回错误：{code}"
    };
}

internal sealed class MomokoUnavailableException(string message,Exception? inner=null):Exception(message,inner);

internal sealed record MomokoEnvelope<T>(int Code,string? Message,T? Data);
internal sealed record MomokoError(int Code,string? Message);
internal sealed record MomokoEmpty;
// Game 为客户端所属的游戏（启动器本身为空）；ServerId 为已选好的服务器；VerifyCode 为授权页是否请玩家核对代码。
internal sealed record MomokoClientAuthRequest(string Game,string DeviceId,string Device,string ServerId,bool VerifyCode);
internal sealed record MomokoClientAuthorization(string DeviceCode,string UserCode,long Interval,long ExpiresIn);
internal sealed record MomokoClientTokenRequest(string DeviceCode);
internal sealed record MomokoRefreshRequest(string RefreshToken);
internal sealed record MomokoTokens(string? AccessToken,string? RefreshToken,long ExpiresIn);
internal sealed record MomokoMe(string Id,string Username,string? Name,string? Email,bool EmailVerified,string? Avatar,
    bool TotpEnabled,DateTimeOffset? CreateTime,DateTimeOffset? LastLoginAt);
// AppIcon and AppBackground: links (object storage) of the icon and the background (image or video) uploaded
// for this server in Momoko; the launcher shows only these, empty when not uploaded.
internal sealed record MomokoServerBrief(string Id,string Game,string? GameName,string Name,string? State,int Online,string? Theme,
    string? AppIcon,string? AppBackground);
// The passport user's account in the game (the game creates it on the first
// ticket login); null until then.
internal sealed record MomokoGameAccount(string PlayerId,string? DisplayId,string? Account,string? Nickname,int Level,string? AvatarAsset);
internal sealed record MomokoEndpoints(string Sdk,string Game,string Resource);
// Access: ok, no_access (invite-only server and no accepted invite) or banned (the passport is banned from the server,
// see Ban). Ready: the server can be launched now.
internal sealed record MomokoLaunchServer(MomokoServerBrief Server,MomokoEndpoints Endpoints,MomokoGameAccount? Account,string? Access,bool Ready,
    DateTimeOffset? LastLaunchAt,MomokoBan? Ban);
// The passport's ban on a server: Until is null for a permanent ban; Reason is shown to the player.
internal sealed record MomokoBan(DateTimeOffset? Until,string? Reason);
internal sealed record MomokoLaunchServers(MomokoLaunchServer[] Servers);
internal sealed record MomokoTicket(string Ticket,long ExpiresIn);
// Sha256: lowercase hex of the encrypted package; PublicKey: the version's RSA public key (PKIX DER, base64).
internal sealed record MomokoLaunchHook(string Id,string Sha256,long Size,string PublicKey);
internal sealed record MomokoLaunchHookKeyRequest(string Request);
internal sealed record MomokoLaunchHookKey(string Key);
