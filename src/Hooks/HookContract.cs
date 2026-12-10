namespace Momoko.Launcher.Hooks;

// 启动器与 Hook 包之间的约定：game.json 的格式（GameDescription）、交给游戏的启动上下文（Games.GameLauncher 的 MOMOKO_* 环境变量）
// 与游戏通道的消息（Games.GamePipe）。game.json 只增不改：启动器不认识的设置控件按项显示「需要更新启动器」，不让整个游戏
// 不能启动；启动上下文变了 Context 加一，由 Hook 自己判断。Hook 包头部的 client 是游戏客户端版本，与这里无关。
internal static class HookContract
{
    // 启动上下文的版本（环境变量 MOMOKO_LAUNCH）。
    public const string Context="1";
    public const string Platform="windows";
}
