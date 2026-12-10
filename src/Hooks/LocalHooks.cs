#if DEV
using System.Security.Cryptography;
using Momoko.Launcher.Core;

namespace Momoko.Launcher.Hooks;

// 开发版拖进窗口的启动组件：不加密的 .mhook（各游戏 windows-hook 的 pack.cmd 产出），按包头里的游戏存为
// data\dev-hooks\<游戏>.mhook。有它时代替 Momoko 下发的包，移除后回到 Momoko 下发的。
internal static class LocalHooks
{
    // 读出的本地包与它的文件信息（开发面板显示）。
    public sealed record Loaded(HookPackage Package,long Size,string Sha256,DateTime SavedAt);

    private static string PathOf(string game)=>Path.Combine(AppPaths.DevHooks,game+".mhook");

    // 校验拖入的包并存下，替换这个游戏原来的本地包。
    public static Loaded Save(byte[] data)
    {
        var package=HookPackage.Read(HookPackage.LocalId,data);
        if(package.Platform!=HookContract.Platform)
            throw new InvalidDataException($"这是 {package.Platform} 的启动组件，启动器只用 {HookContract.Platform} 的。");
        Directory.CreateDirectory(AppPaths.DevHooks);
        var path=PathOf(package.Game);
        var temporary=path+".tmp";
        File.WriteAllBytes(temporary,data);
        File.Move(temporary,path,true);
        return new Loaded(package,data.LongLength,Hash(data),File.GetLastWriteTime(path));
    }

    // 这个游戏的本地包；没有时为 null。
    public static Loaded? Read(string game)
    {
        var path=PathOf(game);
        if(!File.Exists(path))return null;
        var data=File.ReadAllBytes(path);
        return new Loaded(HookPackage.Read(HookPackage.LocalId,data),data.LongLength,Hash(data),File.GetLastWriteTime(path));
    }

    public static void Remove(string game)=>File.Delete(PathOf(game));

    private static string Hash(byte[] data)=>Convert.ToHexStringLower(SHA256.HashData(data));
}
#endif
