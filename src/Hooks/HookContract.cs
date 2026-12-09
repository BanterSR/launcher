namespace Momoko.Launcher.Hooks;

// 启动器与 Hook 包之间的约定：game.json 的格式（GameDescription）、交给游戏的启动上下文（Games.GameLauncher 的 MOMOKO_* 环境变量）
// 与游戏通道的消息（Games.GamePipe）。约定变了 Client 加一，Hook 包要按新的 Client 重新打包上传；启动器别的改动不加。
internal static class HookContract
{
    // Hook 包头部的 client 要与它相等：大于它是启动器旧了，小于它是 Hook 包还没跟上这个启动器。
    public const long Client=1;
    // 启动上下文的版本（环境变量 MOMOKO_LAUNCH）。
    public const string Context="1";
    public const string Platform="windows";
}
