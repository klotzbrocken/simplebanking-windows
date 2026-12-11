using System.Drawing.Drawing2D;

namespace SimpleBanking;
internal sealed partial class MainWindow
{
    Image? themeWallpaper;
    bool wideWindow;
    internal bool IsWideWindow=>wideWindow;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct CaptionRect { public int Left,Top,Right,Bottom; }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out CaptionRect value,int size);

    Rectangle CaptionButtonBounds()
    {
        const int captionButtonBounds=5;
        if(DwmGetWindowAttribute(Handle,captionButtonBounds,out var bounds,
            System.Runtime.InteropServices.Marshal.SizeOf<CaptionRect>())==0 &&
            bounds.Right>bounds.Left&&bounds.Bottom>bounds.Top)
            return Rectangle.FromLTRB(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom);

        int width=LogicalToDeviceUnits(46)*3;
        return new Rectangle(Width-width-LogicalToDeviceUnits(8),0,width,LogicalToDeviceUnits(30));
    }
    internal void FitWindowToDisplay(){
        if(IsDisposed||WindowState!=FormWindowState.Normal)return;
        var area=Screen.FromControl(this).WorkingArea;
        var frame=new Size(Width-ClientSize.Width,Height-ClientSize.Height);
        MinimumSize=MaximumSize=Size.Empty;
        var target=WindowPlacement.MainClient(wideWindow,DeviceDpi,frame,area);
        var minimum=target;
        ClientSize=target;
        MinimumSize=minimum+frame;
        MaximumSize=Size.Empty;
        Location=WindowPlacement.Clamp(Bounds,area);
    }
    protected override void OnShown(EventArgs e){base.OnShown(e);FitWindowToDisplay();}
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(!IsLocked&&keyData==(Keys.Control|Keys.F))
        {
            if(headerLayers.Search)search.Focus();
            else SetHeaderLayers(headerLayers.ToggleSearch());
            return true;
        }
        if(keyData==Keys.Escape&&sidebarTransfer is { IsDisposed:false })
        {
            CloseSidebarDashboard();
            return true;
        }
        if(keyData==Keys.Escape&&(headerLayers.Search||headerLayers.Filter))
        {
            SetHeaderLayers(default);
            RefreshEntries();
            return true;
        }
        if(keyData==(Keys.Control|Keys.Alt|Keys.S)&&wideWindow)
        {
            ToggleTransactionSidebar();
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
    protected override void OnDpiChanged(DpiChangedEventArgs e){
        MinimumSize=MaximumSize=Size.Empty;base.OnDpiChanged(e);
        if(IsHandleCreated)BeginInvoke(new Action(()=>{if(!IsDisposed){FitWindowToDisplay();ApplyPreferences();}}));
    }
    internal void ToggleWindowWidth(){
        wideWindow=WindowState!=FormWindowState.Normal||!wideWindow;
        WindowState=FormWindowState.Normal;
        sidebarOpen=false;
        sidebarCategory=null;CloseSidebarDashboard();
        FormBorderStyle=wideWindow?FormBorderStyle.Sizable:FormBorderStyle.FixedSingle;

        int center=Left+Width/2;
        FitWindowToDisplay();
        var area=Screen.FromControl(this).WorkingArea;Left=Math.Max(area.Left,Math.Min(center-Width/2,area.Right-Width));
        themeWallpaper?.Dispose();themeWallpaper=Theme.Image(ClientSize.Width/(DeviceDpi/96f)>=594?"wallpaperWide":"wallpaper")??Theme.Image("wallpaper");RefreshEntries();Invalidate(true);
    }
    protected override void WndProc(ref Message m){

        const int systemCommand=0x0112, maximize=0xF030;
        if(m.Msg==systemCommand&&((long)m.WParam&0xFFF0)==maximize)
        {
            ToggleWindowWidth();
            return;
        }
        base.WndProc(ref m);
        if((m.Msg==0x7e||m.Msg==0x1a)&&IsHandleCreated&&!IsDisposed)
            BeginInvoke(new Action(()=>{if(!IsDisposed)FitWindowToDisplay();}));
    }

    internal void PaintMood(Graphics graphics,Rectangle bounds){
        if(bounds.Width<=0||bounds.Height<=0)return;
        var p=BalancePresentation.Create(CurrentBalance,Preferences);
        using var brush=new LinearGradientBrush(bounds,p.Top,p.Bottom,90f);
        brush.InterpolationColors=new ColorBlend{Colors=[p.Top,p.Bottom,ThemePalette.Blend(p.Bottom,Theme.Surface,.4)],Positions=[0f,.48f,1f]};
        graphics.FillRectangle(brush,bounds);
        if(themeWallpaper!=null)graphics.DrawImage(themeWallpaper,bounds);
    }
    protected override void OnPaintBackground(PaintEventArgs e){if(Preferences==null){base.OnPaintBackground(e);return;}PaintMood(e.Graphics,ClientRectangle);}
}
