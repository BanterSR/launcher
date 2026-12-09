using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Momoko.Launcher.Core;
using Momoko.Launcher.Services;

namespace Momoko.Launcher.Games;

// 游戏与启动器之间的通道（启动上下文 MOMOKO_PIPE 是管道名）。Hook 的 DLL 每次请求连接一次，写一行请求，读回复
// （UTF-8，一行一条，字段用 \t 分隔）：
//   login        游戏内通行证登录：启动器在浏览器打开授权页后回 browser\t授权页，最后回 session\t字段=值\t…（游戏服务器票据登录
//                回包的顶层字段）或 error\t说明。DLL 关闭管道即取消这次登录。
//   open\t地址   在浏览器打开 Momoko 的页面（如付款页）：回 browser\t地址，或 error\t说明。
// 管道只给当前用户、只有一个实例，只接受这次启动的游戏进程；游戏退出后关闭。
internal sealed partial class GamePipe:IDisposable
{
    public delegate Task<SdkSession> LoginHandler(Action<string> showPage,CancellationToken cancellation);

    private const string LoginRequest="login";
    private const string OpenRequest="open\t";
    private const int RequestLimit=4096;
    private static readonly TimeSpan RequestTimeout=TimeSpan.FromSeconds(10);

    private readonly string game;
    private readonly LoginHandler? login;
    private readonly Func<string,string?> open;
    private readonly NamedPipeServerStream pipe;
    private readonly CancellationTokenSource stop=new();
    private int disposed;

    public string Name { get; }

    // login 为 null 时不接受登录（游戏由启动器登录）；open 打开页面，回失败原因或 null。
    public GamePipe(string game,LoginHandler? login,Func<string,string?> open)
    {
        this.game=game;this.login=login;this.open=open;
        Name="momoko-"+game+"-"+Guid.NewGuid().ToString("N");
        pipe=new NamedPipeServerStream(Name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance);
    }

    [LibraryImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint processId);

    public void Serve(int processId)=>_=ServeAsync(processId);

    private async Task ServeAsync(int processId)
    {
        try
        {
            using var process=Process.GetProcessById(processId);
            var exited=process.WaitForExitAsync(stop.Token);
            while(true)
            {
                var connected=pipe.WaitForConnectionAsync(stop.Token);
                if(await Task.WhenAny(connected,exited)==exited)break;
                await connected;
                await HandleAsync(processId);
                if(pipe.IsConnected)pipe.Disconnect();
            }
        }
        catch(Exception) when(stop.IsCancellationRequested){}
        catch(Exception error) when(error is IOException or InvalidOperationException or ObjectDisposedException or ArgumentException)
        {
            LauncherLog.Error($"[{game}] 游戏通道出错，已关闭："+error.Message);
        }
        finally
        {
            Dispose();
        }
    }

    private async Task HandleAsync(int processId)
    {
        if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var client)||client!=(uint)processId)
        {
            LauncherLog.Warn($"[{game}] 拒绝了不是这次游戏进程的通道连接：PID={client}，游戏 PID={processId}");
            return;
        }
        var request=await ReadRequestAsync();
        if(request is not null&&request.StartsWith(OpenRequest,StringComparison.Ordinal))
        {
            var page=request[OpenRequest.Length..];
            var problem=open(page);
            if(problem is null)Send("browser",page);
            else
            {
                LauncherLog.Warn($"[{game}] 游戏要打开的页面没有打开：{page}（{problem}）");
                Send("error",problem);
            }
            return;
        }
        if(request!=LoginRequest)
        {
            LauncherLog.Warn($"[{game}] 游戏通道收到无法识别的请求："+(request??"（连接已关闭或超时）"));
            return;
        }
        if(login is null)
        {
            Send("error","這個遊戲由啟動器登入。");
            return;
        }
        LauncherLog.Write($"[{game}] 游戏请求通行证登录。");
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var closed=WatchClosedAsync(cancel);
        try
        {
            var session=await login(page=>Send("browser",page),cancel.Token);
            Send(["session",..session.Fields.Select(field=>field.Key+"="+field.Value)]);
            LauncherLog.Ok($"[{game}] 游戏内通行证登录成功"+(session["playerId"] is {} player?"：玩家 "+player:"。"));
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested)
        {
            LauncherLog.Write(stop.IsCancellationRequested?$"[{game}] 游戏通道关闭，已停止这次通行证登录。":$"[{game}] 游戏取消了通行证登录。");
        }
        catch(Exception error)
        {
            LauncherLog.Warn($"[{game}] 游戏内通行证登录失败："+error.Message);
            Send("error",error.Message);
        }
        finally
        {
            cancel.Cancel();
            await closed;
        }
    }

    private async Task<string?> ReadRequestAsync()
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(RequestTimeout);
        var buffer=new byte[RequestLimit];
        var length=0;
        try
        {
            while(length<buffer.Length)
            {
                var read=await pipe.ReadAsync(buffer.AsMemory(length,1),timeout.Token);
                if(read==0)return null;
                if(buffer[length]==(byte)'\n')return Encoding.UTF8.GetString(buffer,0,length).TrimEnd('\r');
                length+=read;
            }
            return null;
        }
        catch(OperationCanceledException) when(!stop.IsCancellationRequested){return null;}
        catch(IOException){return null;}
    }

    // 登录进行中游戏不再写入；读到结束或出错说明游戏关闭了管道。
    private async Task WatchClosedAsync(CancellationTokenSource cancel)
    {
        var buffer=new byte[1];
        try
        {
            if(await pipe.ReadAsync(buffer,cancel.Token)>0)LauncherLog.Warn($"[{game}] 登录进行中游戏又写入了通道，按取消处理。");
            cancel.Cancel();
        }
        catch(OperationCanceledException){}
        catch(IOException){cancel.Cancel();}
        catch(ObjectDisposedException){}
    }

    private void Send(params string[] fields)
    {
        var line=string.Join('\t',fields.Select(field=>field.Replace('\t',' ').Replace('\r',' ').Replace('\n',' ')))+"\n";
        try{pipe.Write(Encoding.UTF8.GetBytes(line));}
        catch(Exception error) when(error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            LauncherLog.Warn($"[{game}] 写入游戏通道失败："+error.Message);
        }
    }

    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        stop.Cancel();
        pipe.Dispose();
    }
}
