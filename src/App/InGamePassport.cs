using Momoko.Launcher.Core;
using Momoko.Launcher.Host;
using Momoko.Launcher.Services;

namespace Momoko.Launcher.App;

// 游戏内通行证登录：第一次照游戏官方 SDK 的做法跳到浏览器单点授权（docs/login-protocol.md 第 1.1 节，声明游戏与已选好的服务器，
// 授权页由这里直接打开、不核对代码），设备 ID 与启动器自己的会话分开，玩家可以在浏览器里选择任一通行证账号。
// 授权得到的会话保存在 credential（按 Momoko 地址与游戏分开），之后在它的有效期内直接申请这台服务器的启动票据，失效时才重新授权。
internal sealed class InGamePassport(MomokoClient momoko,string serverId,string game,string deviceId,string device,string credential)
{
    public async Task<string> AuthorizeTicketAsync(Action<string> showPage,CancellationToken cancellation)
    {
        var access=await SavedAsync(cancellation)??await AuthorizeAsync(showPage,cancellation);
        var ticket=await momoko.TicketAsync(access,serverId,cancellation);
        LauncherLog.Write($"[{game}] 游戏内通行证登录：已取得启动票据");
        return ticket.Ticket;
    }

    // 用保存的会话换新的访问令牌；没有保存或已失效时回 null。
    private async Task<string?> SavedAsync(CancellationToken cancellation)
    {
        var saved=CredentialStore.Load(credential);
        if(saved is null)return null;
        try{return Keep(await momoko.RefreshAsync(saved.Secret,cancellation));}
        catch(MomokoException error) when(error.Unauthorized)
        {
            CredentialStore.Delete(credential);
            LauncherLog.Write($"[{game}] 游戏内通行证登录：保存的登录已失效，重新授权");
            return null;
        }
    }

    private async Task<string> AuthorizeAsync(Action<string> showPage,CancellationToken cancellation)
    {
        var started=await momoko.AuthorizeClientAsync(new MomokoClientAuthRequest(game,deviceId,device,serverId,false),cancellation);
        var page=momoko.AuthorizationPage(started.UserCode);
        var interval=(int)Math.Clamp(started.Interval,1,30);
        var expires=DateTime.UtcNow.AddSeconds(Math.Max(30,started.ExpiresIn));
        showPage(page);
        UiDispatcher.Instance.Run(()=>HostWindow.OpenExternal(page));
        LauncherLog.Write($"[{game}] 游戏内通行证登录：已在浏览器中打开授权页，服务器 {serverId}");
        while(true)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval),cancellation);
            if(DateTime.UtcNow>=expires)
                throw new MomokoException(System.Net.HttpStatusCode.BadRequest,"PASSPORT_AUTH_EXPIRED",
                    MomokoException.Describe(System.Net.HttpStatusCode.BadRequest,"PASSPORT_AUTH_EXPIRED"));
            try{return Keep(await momoko.ClientTokenAsync(started.DeviceCode,cancellation));}
            catch(MomokoException error) when(error.Code=="PASSPORT_AUTH_PENDING"){}
            catch(MomokoException error) when(error.Code=="PASSPORT_AUTH_SLOW_DOWN"){interval+=2;}
            catch(MomokoUnavailableException error){LauncherLog.Warn($"[{game}] 游戏内通行证登录：等待授权时连接 Momoko 失败，稍后重试："+error.Message);}
        }
    }

    // 刷新会轮换两枚令牌：新的刷新令牌替换保存的那枚，回访问令牌。
    private string Keep(MomokoTokens tokens)
    {
        if(string.IsNullOrEmpty(tokens.AccessToken)||string.IsNullOrEmpty(tokens.RefreshToken))
            throw new MomokoUnavailableException("Momoko 通行证没有返回登录令牌。");
        CredentialStore.Save(credential,game,tokens.RefreshToken,"Momoko 启动器保存的游戏内通行证登录");
        return tokens.AccessToken;
    }
}
