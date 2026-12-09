using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Momoko.Launcher.Games;

// inject.method = remote：挂起创建游戏进程，先让进程装载器初始化，再在游戏进程里用 LoadLibraryW 按绝对路径加载 Hook 的 DLL，
// 调用它的初始化导出（返回 1 为成功），最后恢复主线程。失败或超时时结束这个进程。不往游戏目录放文件。
internal static unsafe partial class RemoteInjector
{
    private const uint CreateSuspended=0x4;
    private const uint CreateUnicodeEnvironment=0x400;
    private const uint MemCommitReserve=0x3000;
    private const uint MemRelease=0x8000;
    private const uint PageReadWrite=0x4;
    private const uint WaitTimeout=258;
    private const uint WaitFailed=0xffffffff;
    private const uint StillActive=259;
    private const uint MemImage=0x1000000;
    private static readonly TimeSpan InitializationTimeout=TimeSpan.FromSeconds(30);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public uint Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public uint X;
        public uint Y;
        public uint Width;
        public uint Height;
        public uint XChars;
        public uint YChars;
        public uint Fill;
        public uint Flags;
        public ushort ShowWindow;
        public ushort ReservedSize;
        public nint ReservedBytes;
        public nint Input;
        public nint Output;
        public nint Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [LibraryImport("kernel32.dll",SetLastError=true)]
    private static partial nuint VirtualQueryEx(SafeProcessHandle process,nint address,out MemoryInfo memory,nuint size);

    [LibraryImport("kernel32.dll",EntryPoint="K32GetMappedFileNameW",SetLastError=true)]
    private static partial uint GetMappedFileName(SafeProcessHandle process,nint address,char* name,uint capacity);

    [LibraryImport("kernel32.dll",EntryPoint="CreateProcessW",SetLastError=true,StringMarshalling=StringMarshalling.Utf16)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(string application,char* command,nint processAttributes,nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)]bool inherit,uint flags,char* environment,string directory,ref StartupInfo startup,out ProcessInfo info);

    [LibraryImport("kernel32.dll",SetLastError=true)]
    private static partial nint VirtualAllocEx(SafeProcessHandle process,nint address,nuint size,uint allocation,uint protection);

    [LibraryImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualFreeEx(SafeProcessHandle process,nint address,nuint size,uint freeType);

    [LibraryImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteProcessMemory(SafeProcessHandle process,nint address,byte* buffer,nuint size,out nuint written);

    [LibraryImport("kernel32.dll",SetLastError=true)]
    private static partial SafeWaitHandle CreateRemoteThread(SafeProcessHandle process,nint attributes,nuint stack,nint entry,nint argument,uint flags,out uint threadId);

    [LibraryImport("kernel32.dll",SetLastError=true)]
    private static partial uint WaitForSingleObject(SafeWaitHandle handle,uint milliseconds);

    [LibraryImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeThread(SafeWaitHandle thread,out uint code);

    [LibraryImport("kernel32.dll",SetLastError=true)]
    private static partial uint ResumeThread(SafeWaitHandle thread);

    [LibraryImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle process,uint code);

    public static int Start(ProcessStartInfo start,string library,string initializeExport,Action<string> log,CancellationToken cancellation)
    {
        var command=new StringBuilder();
        AppendArgument(command,start.FileName);
        foreach(var argument in start.ArgumentList)AppendArgument(command,argument);
        var commandBuffer=(command.ToString()+"\0").ToCharArray();
        var environment=string.Join('\0',start.Environment.Where(pair=>pair.Value is not null)
            .OrderBy(pair=>pair.Key,StringComparer.OrdinalIgnoreCase).Select(pair=>pair.Key+"="+pair.Value))+"\0\0";
        var startup=new StartupInfo
        {
            Size=(uint)sizeof(StartupInfo),
        };
        ProcessInfo info;
        cancellation.ThrowIfCancellationRequested();
        fixed(char* commandPointer=commandBuffer)
        fixed(char* environmentPointer=environment)
        {
            if(!CreateProcess(start.FileName,commandPointer,0,0,false,CreateSuspended|CreateUnicodeEnvironment,
                environmentPointer,start.WorkingDirectory,ref startup,out info))
                throw Error("创建挂起的游戏进程失败");
        }
        using var process=new SafeProcessHandle(info.Process,true);
        using var primaryThread=new SafeWaitHandle(info.Thread,true);
        nint remotePath=0;
        var resumed=false;
        try
        {
            InitializeLoader(process,cancellation);
            var path=Encoding.Unicode.GetBytes(library+"\0");
            remotePath=VirtualAllocEx(process,0,(nuint)path.Length,MemCommitReserve,PageReadWrite);
            if(remotePath==0)throw Error("分配启动组件路径失败");
            fixed(byte* data=path)
            {
                if(!WriteProcessMemory(process,remotePath,data,(nuint)path.Length,out var written)||written!=(nuint)path.Length)
                    throw Error("写入启动组件路径失败");
            }
            var load=RemoteSystemExport(info.ProcessId,"kernel32.dll","LoadLibraryW");
            RunThread(process,load,remotePath,cancellation);
            var module=FindModule(info.ProcessId,item=>string.Equals(item.FileName,library,StringComparison.OrdinalIgnoreCase));
            if(module is null)throw new InvalidOperationException("游戏进程没有加载启动组件："+library);
            if(!VirtualFreeEx(process,remotePath,0,MemRelease))throw Error("释放启动组件路径失败");
            remotePath=0;
            var local=NativeLibrary.Load(library);
            nint initialize;
            try
            {
                initialize=module.BaseAddress+(NativeLibrary.GetExport(local,initializeExport)-local);
            }
            finally
            {
                NativeLibrary.Free(local);
            }
            if(RunThread(process,initialize,0,cancellation)!=1)
                throw new InvalidOperationException($"启动组件初始化失败（游戏进程 PID={info.ProcessId}），请查看日志目录里这个游戏的 Hook 日志。");
            cancellation.ThrowIfCancellationRequested();
            if(ResumeThread(primaryThread)!=1)throw Error("恢复游戏主线程失败");
            resumed=true;
            log($"启动组件已加载并初始化，PID={info.ProcessId}。");
            return checked((int)info.ProcessId);
        }
        catch(Exception error)
        {
            if(!resumed&&!TerminateProcess(process,1))
                throw new AggregateException(error,Error("结束启动失败的游戏进程失败，PID="+info.ProcessId));
            throw;
        }
    }

    private static void InitializeLoader(SafeProcessHandle process,CancellationToken cancellation)
    {
        var ntdll=NativeLibrary.Load("ntdll.dll");
        try
        {
            var offset=NativeLibrary.GetExport(ntdll,"RtlExitUserThread")-ntdll;
            var target=FindMappedModule(process,"ntdll.dll",ntdll);
            if(target==0)throw new InvalidOperationException("挂起的游戏进程未映射 ntdll.dll。");
            // 初始化装载器，原版入口的主线程仍然挂起。
            if(RunThread(process,target+offset,0,cancellation)!=0)
                throw new InvalidOperationException("游戏进程装载器初始化失败。");
        }
        finally
        {
            NativeLibrary.Free(ntdll);
        }
    }

    private static nint FindMappedModule(SafeProcessHandle process,string name,nint preferred)
    {
        var buffer=new char[32768];
        bool Matches(nint address)
        {
            fixed(char* pointer=buffer)
            {
                var count=GetMappedFileName(process,address,pointer,(uint)buffer.Length);
                return count>0&&count<buffer.Length&&string.Equals(Path.GetFileName(new string(buffer,0,(int)count)),name,StringComparison.OrdinalIgnoreCase);
            }
        }
        if(VirtualQueryEx(process,preferred,out var candidate,(nuint)sizeof(MemoryInfo))!=0&&candidate.Type==MemImage&&Matches(candidate.AllocationBase))
            return candidate.AllocationBase;
        nint cursor=0;
        while(VirtualQueryEx(process,cursor,out var memory,(nuint)sizeof(MemoryInfo))!=0)
        {
            if(memory.Type==MemImage&&memory.BaseAddress==memory.AllocationBase&&Matches(memory.AllocationBase))
                return memory.AllocationBase;
            var next=memory.BaseAddress+(nint)memory.RegionSize;
            if(next<=cursor)break;
            cursor=next;
        }
        return 0;
    }

    private static uint RunThread(SafeProcessHandle process,nint entry,nint argument,CancellationToken cancellation)
    {
        using var thread=CreateRemoteThread(process,0,0,entry,argument,0,out _);
        if(thread.IsInvalid)throw Error("创建启动组件线程失败");
        var timer=Stopwatch.StartNew();
        while(true)
        {
            cancellation.ThrowIfCancellationRequested();
            var result=WaitForSingleObject(thread,100);
            if(result==0)break;
            if(result==WaitFailed)throw Error("等待启动组件线程失败");
            if(result!=WaitTimeout)throw new InvalidOperationException("启动组件线程等待结果异常："+result);
            if(timer.Elapsed>=InitializationTimeout)throw new TimeoutException("启动组件初始化超时。");
        }
        if(!GetExitCodeThread(thread,out var code))throw Error("读取启动组件执行结果失败");
        if(code==StillActive)throw new InvalidOperationException("启动组件线程尚未结束。");
        return code;
    }

    private static nint RemoteSystemExport(uint processId,string library,string name)
    {
        var handle=NativeLibrary.Load(library);
        try
        {
            var address=NativeLibrary.GetExport(handle,name);
            var owner=FindModule((uint)Environment.ProcessId,module=>address>=module.BaseAddress&&address<module.BaseAddress+module.ModuleMemorySize)
                ??throw new InvalidOperationException("无法确定系统导出的所属模块："+name);
            var target=FindModule(processId,module=>string.Equals(module.ModuleName,owner.ModuleName,StringComparison.OrdinalIgnoreCase))
                ??throw new InvalidOperationException("游戏进程缺少系统模块："+owner.ModuleName);
            return target.BaseAddress+(address-owner.BaseAddress);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static ProcessModule? FindModule(uint processId,Func<ProcessModule,bool> match)
    {
        using var process=Process.GetProcessById(checked((int)processId));
        foreach(ProcessModule module in process.Modules)
            if(match(module))return module;
        return null;
    }

    private static void AppendArgument(StringBuilder command,string argument)
    {
        if(argument.Contains('\0'))throw new InvalidDataException("启动参数含有空字符。");
        if(command.Length>0)command.Append(' ');
        command.Append('"');
        var slashes=0;
        foreach(var character in argument)
        {
            if(character=='\\'){slashes++;continue;}
            command.Append('\\',character=='"'?slashes*2+1:slashes);
            command.Append(character);
            slashes=0;
        }
        command.Append('\\',slashes*2);
        command.Append('"');
    }

    private static Win32Exception Error(string message)
    {
        var code=Marshal.GetLastPInvokeError();
        return new Win32Exception(code,message+"："+new Win32Exception(code).Message);
    }
}
