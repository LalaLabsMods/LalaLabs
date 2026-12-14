using System.Runtime.InteropServices;

namespace LalaLabs;

// Owns only a clipping region on LalaLabs' separate, borderless viewport.
// Never subclasses a window or changes Dalamud's shared viewport settings.
internal sealed class DetachedWindowCorners : IDisposable
{
    private readonly string marker="LalaLabs.Corners."+Guid.NewGuid().ToString("N");
    private nint window, previousRegion;
    private (nint Window,int Width,int Height,int Radius) applied;
    private long retryAfter;

    internal void Update(nint handle,int width,int height,int radius)
    {
        if(!OperatingSystem.IsWindows() || handle==0 || width<1 || height<1){Clear();return;}
        radius=Math.Clamp(radius,0,Math.Min(width,height)/2);
        var request=(handle,width,height,radius);
        if(request==applied || Environment.TickCount64<retryAfter)return;
        if(window!=0 && window!=handle)Clear();
        if(!GetWindowRect(handle,out var rect) || rect.Right-rect.Left!=width || rect.Bottom-rect.Top!=height)
            return; // The platform viewport may still be completing this frame's resize.
        GetWindowThreadProcessId(handle,out var process);
        if(process!=(uint)Environment.ProcessId)return;
        // A reused HWND no longer carries our marker. Do not restore its old
        // region or assume that a newly created desktop window belongs to us.
        if(window!=0 && GetPropW(window,marker)!=1){DeletePrevious();window=0;}
        if(window==0)
        {
            var saved=CreateRectRgn(0,0,0,0);
            if(saved==0){retryAfter=Environment.TickCount64+1000;return;}
            if(GetWindowRgn(handle,saved)==0){DeleteObject(saved);saved=0;}
            if(!SetPropW(handle,marker,1)){if(saved!=0)DeleteObject(saved);return;}
            window=handle;previousRegion=saved;
        }
        var region=CreateRoundRectRgn(0,0,width+1,height+1,radius*2,radius*2);
        if(region==0){retryAfter=Environment.TickCount64+1000;return;}
        if(SetWindowRgn(handle,region,true)==0)
        { DeleteObject(region);retryAfter=Environment.TickCount64+1000;return; }
        // Windows owns the new region after success; do not delete it here.
        applied=request;
    }

    internal void Clear()
    {
        if(window!=0 && OperatingSystem.IsWindows() && GetPropW(window,marker)==1)
        {
            if(SetWindowRgn(window,previousRegion,true)!=0)previousRegion=0;
            RemovePropW(window,marker);
        }
        DeletePrevious();window=0;applied=default;retryAfter=0;
    }

    private void DeletePrevious(){if(previousRegion!=0){DeleteObject(previousRegion);previousRegion=0;}}
    public void Dispose()=>Clear();

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left,Top,Right,Bottom; }
    [DllImport("user32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
    [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetPropW(nint hwnd,string name,nint value);
    [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)] private static extern nint GetPropW(nint hwnd,string name);
    [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)] private static extern nint RemovePropW(nint hwnd,string name);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern int GetWindowRgn(nint hwnd,nint region);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern int SetWindowRgn(nint hwnd,nint region,[MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DllImport("gdi32.dll",ExactSpelling=true)] private static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll",ExactSpelling=true)] private static extern nint CreateRoundRectRgn(int left,int top,int right,int bottom,int ellipseWidth,int ellipseHeight);
    [DllImport("gdi32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
}
