using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Momoko.Launcher.Games;

// 游戏目录里直接运行的程序：游戏目录（不含子目录）中任一 exe 的进程都算，启动器自己除外（启动器可以放在游戏目录里）。
internal static partial class GameFolder
{
    private const uint QueryLimitedInformation=0x1000;

    [LibraryImport("kernel32.dll",SetLastError=true)]
    private static partial SafeProcessHandle OpenProcess(uint access,[MarshalAs(UnmanagedType.Bool)]bool inherit,int processId);

    [LibraryImport("kernel32.dll",SetLastError=true,EntryPoint="QueryFullProcessImageNameW")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,char* name,ref uint size);

    public static bool Running(string gamePath)=>RunningProgram(gamePath) is not null;

    // 第一个在运行的程序，格式 "<路径>（PID n）"；没有时为 null。
    public static string? RunningProgram(string gamePath)
    {
        var folder=Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(gamePath))!);
        if(!Directory.Exists(folder))return null;
        var self=Environment.ProcessId;
        foreach(var program in Directory.EnumerateFiles(folder,"*.exe"))
        {
            foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(program)))
            {
                using(process)
                {
                    if(process.Id==self)continue;
                    var image=ImagePath(process.Id);
                    if(image is not null&&string.Equals(Path.GetDirectoryName(image),folder,StringComparison.OrdinalIgnoreCase))
                        return $"{image}（PID {process.Id}）";
                }
            }
        }
        return null;
    }

    private static unsafe string? ImagePath(int processId)
    {
        using var handle=OpenProcess(QueryLimitedInformation,false,processId);
        if(handle.IsInvalid)return null;
        var buffer=new char[32768];var size=(uint)buffer.Length;
        fixed(char* name=buffer)
            return QueryFullProcessImageName(handle,0,name,ref size)?new string(buffer,0,(int)size):null;
    }
}
