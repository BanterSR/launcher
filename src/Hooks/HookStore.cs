using System.Security.Cryptography;
using Momoko.Launcher.Core;
using Momoko.Launcher.Services;

namespace Momoko.Launcher.Hooks;

// 从 Momoko 取一台服务器所属游戏现在的 Windows Hook 包（Momoko docs/client-hook.md「客户端怎么取」）：
// 版本 id 和缓存的一样就用缓存的加密包，不一样才下载并核对大小与 SHA-256；每次都重新申请密钥，在内存里解密。
// 本机只存加密包 data\hooks\<游戏>\<版本 id>.mhook，换了版本就删掉旧的。
internal sealed class HookStore(MomokoClient momoko)
{
    private const int Overhead=12+16;

    public Task<MomokoLaunchHook> CurrentAsync(string access,string serverId,CancellationToken cancellation)
        =>momoko.LaunchHookAsync(access,serverId,HookContract.Platform,cancellation);

    // known：刚取到的版本信息（没有时先取）。下载或申请密钥时版本已被替换，就重新取一次。
    public async Task<HookPackage> AcquireAsync(string access,string serverId,string game,MomokoLaunchHook? known,CancellationToken cancellation)
    {
        for(var attempt=0;;attempt++)
        {
            var info=known??await CurrentAsync(access,serverId,cancellation);
            known=null;
            if(info.Id.Length is 0 or >64||!info.Id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_'))
                throw new InvalidDataException("Momoko 发来的启动组件版本无效。");
            try
            {
                var sealedPackage=await SealedAsync(access,serverId,game,info,cancellation);
                var (session,request)=HookCrypto.NewKeyRequest(info.PublicKey);
                byte[] key;
                try
                {
                    var reply=await momoko.LaunchHookKeyAsync(access,serverId,HookContract.Platform,info.Id,request,cancellation);
                    key=HookCrypto.OpenKey(session,reply.Key,info.Id);
                }
                finally{CryptographicOperations.ZeroMemory(session);}
                byte[] plain;
                try{plain=HookCrypto.OpenPackage(key,sealedPackage);}
                finally{CryptographicOperations.ZeroMemory(key);}
                return HookPackage.Read(info.Id,plain);
            }
            catch(MomokoException error) when(error.Code=="CLIENT_HOOK_NOT_FOUND"&&attempt==0)
            {
                LauncherLog.Warn($"[{game}] 启动组件刚被替换，重新获取。");
            }
        }
    }

    // 开发版的本地包：不加密的 .mhook。
    public static HookPackage ReadLocal(string path)
    {
        var info=new FileInfo(path);
        if(!info.Exists)throw new FileNotFoundException("找不到本地启动组件："+path,path);
        if(info.Length>HookPackage.MaxSize)throw new InvalidDataException("本地启动组件超过 128 MB："+path);
        return HookPackage.Read("local",File.ReadAllBytes(path));
    }

    private async Task<byte[]> SealedAsync(string access,string serverId,string game,MomokoLaunchHook info,CancellationToken cancellation)
    {
        if(info.Size<=Overhead||info.Size>HookPackage.MaxSize+Overhead)throw new InvalidDataException("Momoko 发来的启动组件大小无效。");
        var folder=AppPaths.HookCache(game);
        var path=Path.Combine(folder,info.Id+".mhook");
        if(File.Exists(path))
        {
            var cached=await File.ReadAllBytesAsync(path,cancellation);
            if(Matches(cached,info))return cached;
            LauncherLog.Warn($"[{game}] 缓存的启动组件与 Momoko 不一致，重新下载。");
        }
        LauncherLog.Write($"[{game}] 正在下载启动组件 {info.Id}（{info.Size} 字节）…");
        var data=await momoko.DownloadLaunchHookAsync(access,serverId,HookContract.Platform,info.Id,info.Size,cancellation);
        if(!Matches(data,info))throw new InvalidDataException("下载的启动组件校验失败，请重试。");
        Directory.CreateDirectory(folder);
        var temporary=path+".download";
        await File.WriteAllBytesAsync(temporary,data,cancellation);
        File.Move(temporary,path,true);
        foreach(var old in Directory.EnumerateFiles(folder))
        {
            if(string.Equals(old,path,StringComparison.OrdinalIgnoreCase))continue;
            try{File.Delete(old);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){LauncherLog.Warn("删除旧的启动组件失败："+error.Message);}
        }
        LauncherLog.Ok($"[{game}] 启动组件已下载：{info.Id}");
        return data;
    }

    private static bool Matches(byte[] data,MomokoLaunchHook info)=>data.LongLength==info.Size&&
        string.Equals(Convert.ToHexStringLower(SHA256.HashData(data)),info.Sha256,StringComparison.OrdinalIgnoreCase);
}
