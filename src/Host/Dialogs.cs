using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32;

namespace Momoko.Launcher.Host;

internal static unsafe partial class Dialogs
{
    // filter: pairs of "描述","*.ext;*.ext2".
    public static string? OpenFile(nint owner,string title,string initialPath,params string[] filter)
    {
        var filterText=string.Join('\0',filter)+"\0\0";
        var buffer=new char[32768];
        if(!string.IsNullOrEmpty(initialPath)&&initialPath.Length<buffer.Length-1)initialPath.CopyTo(0,buffer,0,initialPath.Length);
        var directory=string.IsNullOrEmpty(initialPath)?null:Path.GetDirectoryName(initialPath);
        fixed(char* file=buffer)
        fixed(char* filters=filterText)
        fixed(char* caption=title)
        fixed(char* folder=directory)
        {
            var options=new Win32.OPENFILENAMEW
            {
                StructSize=(uint)sizeof(Win32.OPENFILENAMEW),
                Owner=owner,
                Filter=filters,
                FilterIndex=1,
                File=file,
                MaxFile=(uint)buffer.Length,
                InitialDir=directory is not null&&Directory.Exists(directory)?folder:null,
                Title=caption,
                Flags=Win32.OFN_EXPLORER|Win32.OFN_FILEMUSTEXIST|Win32.OFN_PATHMUSTEXIST|Win32.OFN_NOCHANGEDIR
            };
            if(!Win32.GetOpenFileNameW(ref options))return null;
        }
        var end=Array.IndexOf(buffer,'\0');
        return new string(buffer,0,end<0?buffer.Length:end);
    }

    // 系统的选择文件夹对话框（IFileOpenDialog + FOS_PICKFOLDERS），只能选文件系统里的文件夹；取消时回 null。
    public static string? PickFolder(nint owner,string title,string initialPath)
    {
        var clsid=FileOpenDialogClass;
        var iid=typeof(IFileOpenDialog).GUID;
        var created=CoCreateInstance(in clsid,0,ClsctxInprocServer,in iid,out var dialog);
        if(created<0)throw new InvalidOperationException($"打不开选择文件夹的对话框（0x{created:X8}）。");
        try
        {
            dialog.GetOptions(out var options);
            dialog.SetOptions(options|FosPickFolders|FosForceFileSystem|FosPathMustExist|FosNoChangeDir);
            dialog.SetTitle(title);
            if(!string.IsNullOrEmpty(initialPath)&&Directory.Exists(initialPath))
            {
                var shellItem=typeof(IShellItem).GUID;
                if(SHCreateItemFromParsingName(initialPath,0,in shellItem,out var folder)>=0)
                {
                    dialog.SetFolder(folder);
                    ((ComObject)(object)folder).FinalRelease();
                }
            }
            var shown=dialog.Show(owner);
            if(shown==ErrorCancelled)return null;
            if(shown<0)throw new InvalidOperationException($"选择文件夹的对话框出错（0x{shown:X8}）。");
            dialog.GetResult(out var result);
            try
            {
                var got=result.GetDisplayName(SigdnFileSysPath,out var name);
                if(got<0||name==0)throw new InvalidOperationException("所选的不是文件系统里的文件夹。");
                try{return Marshal.PtrToStringUni(name);}
                finally{Marshal.FreeCoTaskMem(name);}
            }
            finally{((ComObject)(object)result).FinalRelease();}
        }
        finally{((ComObject)(object)dialog).FinalRelease();}
    }

    private static readonly Guid FileOpenDialogClass=new("dc1c5a9c-e88a-4dde-a5a1-60f82a20aef7");
    private const uint ClsctxInprocServer=0x1;
    private const uint FosNoChangeDir=0x8,FosPickFolders=0x20,FosForceFileSystem=0x40,FosPathMustExist=0x800;
    private const uint SigdnFileSysPath=0x80058000;
    private const int ErrorCancelled=unchecked((int)0x800704C7);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid,nint outer,uint context,in Guid iid,
        [MarshalUsing(typeof(ComInterfaceMarshaller<IFileOpenDialog>))] out IFileOpenDialog instance);

    [LibraryImport("shell32.dll",StringMarshalling=StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path,nint bindContext,in Guid iid,
        [MarshalUsing(typeof(ComInterfaceMarshaller<IShellItem>))] out IShellItem item);

    public static void Error(nint owner,string text)=>Win32.MessageBoxW(owner,text,"Momoko 启动器",Win32.MB_OK|Win32.MB_ICONERROR);

    // Windows "app mode" (Settings > Personalization > Colors).
    public static bool SystemDark()
    {
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int light&&light==0;
    }
}

// 选择文件夹用到的 Shell 接口，按 ShObjIdl_core.idl 的虚表顺序声明（IFileOpenDialog 展开了 IModalWindow 与 IFileDialog，
// 只声明到用得到的 GetResult）。
[GeneratedComInterface(StringMarshalling=StringMarshalling.Utf16)]
[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
internal partial interface IShellItem
{
    void BindToHandler(nint bindContext,in Guid handler,in Guid iid,out nint result);
    void GetParent(out nint parent);
    [PreserveSig] int GetDisplayName(uint form,out nint name);
    void GetAttributes(uint mask,out uint attributes);
    void Compare(nint other,uint hint,out int order);
}

[GeneratedComInterface(StringMarshalling=StringMarshalling.Utf16)]
[Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
internal partial interface IFileOpenDialog
{
    [PreserveSig] int Show(nint owner);
    void SetFileTypes(uint count,nint specs);
    void SetFileTypeIndex(uint index);
    void GetFileTypeIndex(out uint index);
    void Advise(nint events,out uint cookie);
    void Unadvise(uint cookie);
    void SetOptions(uint options);
    void GetOptions(out uint options);
    void SetDefaultFolder(IShellItem item);
    void SetFolder(IShellItem item);
    void GetFolder(out nint item);
    void GetCurrentSelection(out nint item);
    void SetFileName(string name);
    void GetFileName(out nint name);
    void SetTitle(string title);
    void SetOkButtonLabel(string text);
    void SetFileNameLabel(string label);
    void GetResult(out IShellItem item);
}
