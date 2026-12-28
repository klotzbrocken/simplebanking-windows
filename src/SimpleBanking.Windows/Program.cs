using System.Globalization;

namespace SimpleBanking;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args.SequenceEqual(["--version"]) || (args.Contains("--cli") && args.Contains("--version")))
        {
            var assembly=typeof(Program).Assembly;
            var version=(Attribute.GetCustomAttribute(assembly,typeof(System.Reflection.AssemblyInformationalVersionAttribute))
                as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion;
            Console.WriteLine(version ?? assembly.GetName().Version?.ToString() ?? "Entwicklungs-Build");
            return 0;
        }
        if(args.Contains("--mcp"))return LocalAutomation.RunMcp(args.Contains("--demo"));
        if(args.Contains("--cli"))return LocalAutomation.RunCli(args);
        if (args.Contains("--self-test")) return SelfTests.Run(args);
        if(args.Length==2&&args[0]=="--benchmark-vault"){try{return DesktopRegressionTests.Benchmark(args[1]);}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
        ApplicationConfiguration.Initialize();
        if(args.Contains("--test-tray-lifecycle"))return TrayLifecycleTest.Run();
        if (args.Length == 2 && args[0] == "--render-ui") return UiReview.Render(args[1]);
        var instanceName = "Local\\Simplebanking.Windows." + (args.Contains("--demo") ? "Demo" : "Live");
        using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Open");
        using var mutex = new Mutex(true, instanceName, out var created);
        if (!created) { activation.Set(); return 0; }
        Application.ThreadException += (_, e) => MessageBox.Show("Die Aktion konnte nicht abgeschlossen werden. " + e.Exception.GetType().Name, "simplebanking");
        var renderIndex = Array.IndexOf(args, "--render");
        using var context = new TrayContext(args.Contains("--demo"), args.Contains("--smoke-test"), renderIndex >= 0 && renderIndex + 1 < args.Length ? args[renderIndex + 1] : null, activation);
        Application.Run(context);
        return 0;
    }
}

internal sealed class TrayContext : ApplicationContext
{
    readonly NotifyIcon tray;
    Icon trayIcon = AppArtwork.CreateBankTrayIcon(null);
    readonly MainWindow window;
    readonly BalanceFlyout flyout;
    readonly System.Windows.Forms.Timer? smokeTimer;
    readonly System.Windows.Forms.Timer trayRepairTimer;
    readonly System.Windows.Forms.Timer activationTimer;
    readonly System.Windows.Forms.Timer reminderTimer=new(){Interval=30000};
    readonly System.Windows.Forms.Timer updateTimer=new(){Interval=10000};
    readonly CancellationTokenSource updateLifetime=new();
    int shownReminders;
    bool bankApprovalNotification;
    long lastDoubleClick;
    bool exiting;
    readonly System.Windows.Forms.Timer clickTimer=new() {Interval=SystemInformation.DoubleClickTime};
    public TrayContext(bool demo, bool smoke, string? renderPath, EventWaitHandle activation)
    {
        window = new MainWindow(demo);
        window.LiveSetupRequested += () =>
        {
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!);
                if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName),"dotnet",StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(Program).Assembly.Location);
                using var live = System.Diagnostics.Process.Start(start);
                if (demo) ExitThread();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(window,"simplebanking konnte für die Bankeinrichtung nicht geöffnet werden.");
            }
        };
        flyout = new BalanceFlyout(window);
        var menu = new ContextMenuStrip();
        menu.Items.Add("simplebanking öffnen", null, (_, _) => Open());
        menu.Items.Add("Dashboard",null,(_,_)=>window.OpenDashboard());
        menu.Items.Add("Einstellungen", null, (_, _) => window.OpenSettings());
        var lockItem = menu.Items.Add("Entsperren", null, (_, _) => { if (window.IsLocked) window.RequestUnlock(); else window.Lock(); });
        menu.Opening += (_, _) => lockItem.Text = window.IsLocked ? window.UnlockActionText : "Sperren";
        var exitDemoItem=menu.Items.Add("Demo-Modus verlassen",null,(_,_)=>window.ExitDemoMode());
        menu.Opening+=(_,_)=>exitDemoItem.Visible=window.IsDemo;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => ExitThread());
        tray = new NotifyIcon { Icon = trayIcon, Text = "simplebanking · Konten", ContextMenuStrip = menu, Visible = false };
        window.BalanceChanged+=UpdateTrayIcon;UpdateTrayIcon();
        bool directDebitNotification = false;
        window.ImportantNotice+=()=>{directDebitNotification=false;bankApprovalNotification=false;tray.ShowBalloonTip(6000,"simplebanking","Ein wichtiger Hinweis wartet in der App.",ToolTipIcon.Info);};
        window.BankApprovalNeeded+=bank=>{directDebitNotification=false;bankApprovalNotification=true;tray.ShowBalloonTip(6000,bank+": neue Freigabe nötig","Automatischer Abruf pausiert. Öffne simplebanking und wähle Aktualisieren, um die Bankfreigabe zu starten.",ToolTipIcon.Info);};
        clickTimer.Tick+=(_,_)=>{clickTimer.Stop();if(window.IsLocked)window.OpenMainWindow();else flyout.ShowAtTray();};
        tray.MouseClick += (_, e) => { if(e.Button==MouseButtons.Left && Environment.TickCount64-lastDoubleClick>SystemInformation.DoubleClickTime) {clickTimer.Stop();clickTimer.Start();} };
        tray.MouseDoubleClick+=(_,e)=>{if(e.Button==MouseButtons.Left){lastDoubleClick=Environment.TickCount64;clickTimer.Stop();if(!flyout.IsPinned)flyout.Hide();Open();}};
        window.FormClosing += (_, e) => { if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; window.Hide(); } };
        if(smoke)window.Show();else Open();
        // Explorer can create/recreate the notification area after the app starts.
        // Register twice so the icon is present even when the initial shell callback is missed.
        tray.Visible = true;
        reminderTimer.Tick+=(_,_)=>{int count=window.DueReminderCount();if(count>shownReminders&&!demo){bankApprovalNotification=false;directDebitNotification=false;tray.ShowBalloonTip(5000,"simplebanking",count+" fällige Erinnerungen",ToolTipIcon.Info);}shownReminders=count;};reminderTimer.Start();
        window.DirectDebitsDetected += alerts =>
        {
            if(!window.Preferences.ImportantAlerts||alerts.Any(a=>AttentionInbox.Sensitive(a.Entry)))return;
            directDebitNotification = true;
            bankApprovalNotification = false;
            var alert = alerts[0];
            string title = alerts.Count > 1 ? $"{alerts.Count} Lastschriften" :
                alert.NewCreditor ? "Neue Lastschrift" : "Lastschrift";
            string text = alert.Entry.Merchant;
            if (!string.IsNullOrWhiteSpace(alert.Entry.CreditorId)) text += " · " + alert.Entry.CreditorId;
            if(DirectDebitWatch.Returnable(alert.Entry))text += $"\nSEPA-Basislastschrift: Rückgabe bis {alert.Entry.Date.AddDays(56):dd.MM.yyyy}";
            tray.ShowBalloonTip(7000, title, text, ToolTipIcon.Warning);
        };
        tray.BalloonTipClicked+=(_,_)=>{
            if(directDebitNotification){directDebitNotification=false;Open();window.OpenDirectDebits();}
            else if(bankApprovalNotification)Open();else window.OpenAttentionInbox();
        };
        trayRepairTimer = new() { Interval = 1500 };
        trayRepairTimer.Tick += (_, _) => { tray.Visible = false; tray.Visible = true; trayRepairTimer.Stop(); };
        trayRepairTimer.Start();
        activationTimer = new() { Interval = 250 };
        activationTimer.Tick += (_, _) => { if (activation.WaitOne(0)) Open(); };
        activationTimer.Start();MainForm=window;flyout.RestoreWidget();
        if(!demo&&!smoke)
        {
            updateTimer.Tick+=async (_,_) =>
            {
                updateTimer.Stop();
                try
                {
                    if(!window.IsDemo)window.SetAvailableUpdate(await AppUpdater.Check(true,updateLifetime.Token));
                }
                catch(Exception e) when(e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) {}
                finally
                {
                    if(!exiting){updateTimer.Interval=6*60*60*1000;updateTimer.Start();}
                }
            };
            updateTimer.Start();
        }
        if (smoke)
        {
            smokeTimer = new() { Interval = 2000 };
            smokeTimer.Tick += (_, _) => {
                smokeTimer.Stop();
                if (renderPath != null) { using var bitmap = new Bitmap(window.Width, window.Height); window.DrawToBitmap(bitmap, new Rectangle(0, 0, window.Width, window.Height)); bitmap.Save(renderPath); }
                ExitThread();
            };
            smokeTimer.Start();
        }
    }
    void UpdateTrayIcon(){
        if(window.IsLocked){tray.Text="simplebanking · Gesperrt";return;}
        var account=window.FlyoutAccounts().ElementAtOrDefault(window.SelectedAccountIndex);
        var next=AppArtwork.CreateBankTrayIcon(window.AllAccountsSelected?null:account);
        tray.Icon=next;var old=trayIcon;trayIcon=next;old.Dispose();
        string label="simplebanking · "+(window.IsLocked?"Gesperrt":window.AllAccountsSelected?"Alle Konten":account?.Name??"Konten");
        tray.Text=label[..Math.Min(63,label.Length)];
    }
    void Open() { if(exiting)return;if(window.IsDisposed||flyout.IsDisposed){ExitThread();return;}if(!flyout.IsPinned)flyout.Hide(); window.OpenMainWindow(); }
    protected override void ExitThreadCore()
    {
        if(exiting)return;exiting = true; MainForm=null;updateTimer.Dispose();updateLifetime.Cancel();updateLifetime.Dispose();reminderTimer.Dispose();clickTimer.Dispose(); activationTimer.Dispose(); smokeTimer?.Dispose(); trayRepairTimer.Dispose(); tray.Visible = false; tray.Dispose(); trayIcon.Dispose(); flyout.Dispose(); window.Dispose(); base.ExitThreadCore();
    }
}

internal sealed partial class MainWindow : Form
{
    bool demo;
    bool unlockQueued, unlocking;
    readonly EncryptedStore store;
    BankData data = new();
    string? password;
    readonly ComboBox accounts = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    readonly FlowLayoutPanel searchSuggestions=new() { AutoSize=true, Visible=false };
    readonly TextBox search = new() { PlaceholderText = "Umsätze durchsuchen …", Width = 270 };
    readonly Label balance = new() { AutoSize = true, Font = new Font("Segoe UI", 27, FontStyle.Bold), Margin = new Padding(0, 16, 0, 12) };
    readonly Label status = new() { Dock = DockStyle.Top, Height = 30, Padding = new Padding(16, 5, 8, 0), Visible=false };
    bool hiddenBalance;
    readonly TransactionList transactionList = new() { Dock = DockStyle.Fill };
    bool showCategories;
    HeaderLayers headerLayers;
    readonly HashSet<BookingFilter> bookingFilters=[];
    readonly Label filterResult=new(){AutoSize=false,Width=182,Height=30,ForeColor=ExportDesign.Secondary,TextAlign=ContentAlignment.MiddleLeft};
    readonly FlowLayoutPanel filterSummary=new(){Width=320,Height=34,Visible=false,WrapContents=false};
    readonly FlowLayoutPanel filterPills = new() { AutoSize = true, Visible = false };
    bool unifiedAccounts;
    readonly Dictionary<string,RecurringSummary> recurringCache = new();
    DateOnly? recurringDate;
    internal AppPreferences Preferences { get; private set; }
    internal bool IsDemo => demo;
    internal decimal? EstimatedAvailable { get; private set; }
    readonly bool launchedInDemo;
    internal event Action? LiveSetupRequested;
    internal ThemePalette Theme=>ThemePalette.For(Preferences);
    readonly System.Windows.Forms.Timer refreshTimer = new();
    public MainWindow(bool demo, string? storageDirectory = null,IHelloKeys? helloKeys=null)
    {
        this.demo = demo;this.helloKeys=helloKeys;
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);
        launchedInDemo=demo && storageDirectory==null;
        Preferences=demo||storageDirectory!=null?new AppPreferences{Ephemeral=true}:AppPreferences.Load();
        Icon=AppArtwork.CreateTrayIcon();Disposed+=(_,_)=>{Icon?.Dispose();aiCategoryCancellation?.Cancel();};
        Paint+=(_,e)=>{if(ClientSize.Width>3&&ClientSize.Height>3&&Theme.Border is {} border){using var pen=new Pen(border,3);e.Graphics.DrawRectangle(pen,1,1,ClientSize.Width-3,ClientSize.Height-3);}};
        store = new EncryptedStore(storageDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimplebankingWindows", demo ? "Demo" : "Live"));
        Text = "simplebanking" + (demo ? " · DEMO" : ""); FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=true;ResizeRedraw=true;ClientSize = new Size(360, 688);
        StartPosition = FormStartPosition.CenterScreen; Font = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel); BackColor = Color.FromArgb(248, 250, 249);
        var sidebarCommand=new HeaderIcon("list","Seitenleiste",ToggleTransactionSidebar,()=>sidebarOpen)
        {
            Dock=DockStyle.Fill
        };
        var titleActions=new SidebarWindow
        {
            Name="WindowTitleActions", Owner=this, ShowInTaskbar=false,
            FormBorderStyle=FormBorderStyle.None, StartPosition=FormStartPosition.Manual,
            BackColor=Color.FromArgb(239,240,241), TransparencyKey=Color.FromArgb(239,240,241)
        };
        sidebarCommand.BackColor=titleActions.TransparencyKey;
        titleActions.Controls.Add(sidebarCommand);
        void LayoutTitleActions()
        {
            if(!wideWindow||IsLocked||!Visible||WindowState==FormWindowState.Minimized)
            {
                titleActions.Hide();
                return;
            }

            var buttons=CaptionButtonBounds();
            int size=LogicalToDeviceUnits(24);
            int x=Left+buttons.Left-size-LogicalToDeviceUnits(4);
            int y=Top+buttons.Top+(buttons.Height-size)/2;
            titleActions.Bounds=new Rectangle(x,y,size,size);
            if(!titleActions.Visible)titleActions.Show();
        }
        Move+=(_,_)=>LayoutTitleActions();
        VisibleChanged+=(_,_)=>LayoutTitleActions();
        var header = new Panel { Dock=DockStyle.Top, Height=178,BackColor=Color.Transparent };
        var card = new BalanceCard(this,false) { Dock=DockStyle.Top,Height=140 };
        var accountStrip = new AccountStrip {Location=new Point(12,140),Width=184};
        accountStrip.AccountSelected+=SelectFlyoutAccount;accountStrip.AllSelected+=SelectAllAccounts;
        header.Controls.Add(card);header.Controls.Add(accountStrip);
        BalanceChanged+=()=>{
            accountStrip.Visible=!IsLocked && data.Accounts.Count>1;
            accountStrip.UpdateAccounts(data.Accounts,accounts.SelectedIndex,unifiedAccounts,BalancePresentation.Create(CurrentBalance,Preferences),Theme.BankLogos);
            if(IsLocked)CloseSidebarDashboard();
            transactionList.Visible=!IsLocked&&sidebarDashboard is not {IsDisposed:false}&&sidebarTransfer is not {IsDisposed:false};
            if(IsLocked)status.Text=NeedsSetup?"Richte simplebanking ein, um dein Konto zu verbinden.":"Mit deinem Masterpasswort entsperren.";
        };
        var toolbar = new FlowLayoutPanel { Name="HeaderTools",Visible=false, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12, 5, 12, 5) };
        search.BorderStyle=BorderStyle.None;
        search.PlaceholderText="Händler, Betrag, Monat …";
        search.AccessibleName="Umsätze durchsuchen";
        search.AutoCompleteSource=AutoCompleteSource.CustomSource;
        search.AutoCompleteMode=AutoCompleteMode.Suggest;
        header.SizeChanged += (_,_) => accountStrip.Width = Math.Max(70,header.ClientSize.Width-24);
        foreach (var (title, filter) in new[] { ("Alle",BookingFilter.All), ("Einnahmen",BookingFilter.Income), ("Ausgaben",BookingFilter.Expense), ("Fixkosten",BookingFilter.FixedCosts), ("Unkategorisiert",BookingFilter.Uncategorized), ("Vorgemerkt",BookingFilter.Pending), ("Anhänge",BookingFilter.Attachments), ("Erinnerungen",BookingFilter.Reminders), ("Markiert",BookingFilter.Flagged) }) {
            var pill = new FilterPill(title) { Selected=filter==BookingFilter.All, Tag=filter };
            pill.Click+=(_,_)=>{if(filter==BookingFilter.All)bookingFilters.Clear();else if(!bookingFilters.Add(filter))bookingFilters.Remove(filter);RefreshFilterPills();RefreshEntries();};filterPills.Controls.Add(pill);
        }
        var searchFrame=new Panel
        {
            Name="BookingSearchFrame", Height=34, Visible=false, Padding=new Padding(12,8,12,4),
            BackColor=Theme.Surface
        };
        searchFrame.Controls.Add(search);
        search.Dock=DockStyle.Fill;
        searchFrame.SizeChanged+=(_,_) =>
        {
            if(searchFrame.Width<2||searchFrame.Height<2)return;
            using var outline=ExportDesign.Round(searchFrame.ClientRectangle,
                Math.Min(searchFrame.Width,searchFrame.Height)/2f);
            var oldRegion=searchFrame.Region;
            searchFrame.Region=new Region(outline);
            oldRegion?.Dispose();
        };
        toolbar.Controls.Add(searchFrame);
        toolbar.SetFlowBreak(searchFrame,true);
        toolbar.Controls.Add(searchSuggestions);
        toolbar.SetFlowBreak(searchSuggestions,true);
        void LayoutHeaderTools()
        {
            int width=toolbar.ClientSize.Width-toolbar.Padding.Horizontal;
            if(width<=0)return;
            searchFrame.Width=Math.Max(1,width-searchFrame.Margin.Horizontal);
            searchFrame.BackColor=search.BackColor=Theme.Surface;
            searchSuggestions.MaximumSize=new Size(Math.Max(1,width-searchSuggestions.Margin.Horizontal),0);
            filterPills.MaximumSize=new Size(width,0);
            var pills=filterPills.Controls.OfType<FilterPill>().ToArray();
            int gap=LogicalToDeviceUnits(6);
            int minWidth=pills.Max(pill=>TextRenderer.MeasureText(pill.Text,pill.Font).Width+gap*2);
            int columns=Math.Clamp((width+gap)/(minWidth+gap),1,pills.Length);
            int rows=(pills.Length+columns-1)/columns;
            int perRow=(pills.Length+rows-1)/rows;
            filterPills.SuspendLayout();
            for(int i=0;i<pills.Length;i++)
            {
                int column=i%perRow;
                int count=Math.Min(perRow,pills.Length-i+column);
                int innerWidth=width-gap*(count-1);
                pills[i].Width=innerWidth*(column+1)/count-innerWidth*column/count;
                bool last=column==count-1;
                pills[i].Margin=new Padding(0,0,last?0:gap,gap);
                filterPills.SetFlowBreak(pills[i],last);
            }
            filterPills.ResumeLayout();
        }
        toolbar.SizeChanged+=(_,_)=>LayoutHeaderTools();
        toolbar.VisibleChanged+=(_,_)=>{if(toolbar.Visible)LayoutHeaderTools();};
        var more = new ContextMenuStrip();
        var exitDemoItem=more.Items.Add("Demo-Modus verlassen",null,(_,_)=>ExitDemoMode());
        more.Opening+=(_,_)=>exitDemoItem.Visible=IsDemo;
        more.Items.Add("Entsperren / Einrichten",null,(_,_)=>Unlock());
        more.Items.Add("Einstellungen",null,(_,_)=>OpenSettings());
        void AddOptions(string title,params (string Name,Action Run)[] actions)
        {
            var group=new ToolStripMenuItem(title);
            foreach(var (label,run) in actions)group.DropDownItems.Add(label,null,(_,_)=>run());
            more.Items.Add(group);
        }
        AddOptions("Umsätze",("Aktualisieren",RefreshBank),("Kategorien anzeigen",ToggleCategories),("Umsätze importieren …",ImportStatements),
            ("Ältere Umsätze laden …",LoadHistory),("Was muss ich tun?",OpenAttentionInbox));
        AddOptions("Auswertungen",("Finanzstatus",Dashboard),("Prognose",()=>OpenDashboard(7)),("Fixkosten",()=>OpenDashboard(1,true)),
            ("Abos & Verträge",()=>OpenDashboard(1)),("Ausgabenkalender",()=>OpenDashboard(2)),
            ("Geld-Alter",()=>OpenDashboard(3)),("Lastschriften",OpenDirectDebits),
            ("Regeln & Zuordnungen",()=>OpenDashboard(4)),("Regel-Assistent",OpenRuleAssistant),("AI-Assistent",OpenAiChat));
        AddOptions("Zahlungen",("Überweisung",Transfer),("Zahlungsjournal",OpenPayments),
            ("Übertrag aufs Sparkonto",OpenRoundups),("Überweisungsvorlagen",OpenPaymentTemplates));
        AddOptions("Exportieren",("Als CSV exportieren",ExportCsv),("Als OFX exportieren",ExportOfx),
            ("simple.report · Monatsübersicht",ExportMonthlyReport));
        AddOptions("Konten und Sicherheit",("Bank hinzufügen",AddBank),("Sicherung",Backup),("Wiederherstellen",Restore),
            ("Saldo verbergen",()=>{hiddenBalance=!hiddenBalance;RefreshEntries();}),("Sperren",Lock),("Demo zurücksetzen",ResetDemo));
        var commandHost=new Panel { BackColor=Color.Transparent };
        var commands=new FlowLayoutPanel {
            Padding=new Padding(6),
            Name="TransactionCommands", WrapContents=false, BackColor=Color.Transparent
        };
        HeaderIcon AddCommand(string symbol,string name,Action action,Func<bool>? active=null){
            var icon=new HeaderIcon(symbol,name,action,active);
            commands.Controls.Add(icon);
            return icon;
        }
        void ToggleCategories(){Preferences.ShowCategories=!Preferences.ShowCategories;Preferences.Save();ApplyPreferences();}
        var searchButton=AddCommand("search","Suchen",()=>SetHeaderLayers(headerLayers.Search?default:new(true,true)),()=>headerLayers.Search||bookingFilters.Count>0);
        var categoriesButton=AddCommand("categories","Kategorien anzeigen",ToggleCategories,()=>showCategories);
        AddCommand("dashboard","Dashboard",Dashboard);
        var inboxButton=AddCommand("inbox","Attention Inbox",OpenAttentionInbox);
        var sendButton=AddCommand("send","Geld senden",Transfer);
        var refreshButton=AddCommand("refresh","Aktualisieren",RefreshBank);

        var moreButton=new HeaderIcon("more","Weitere Aktionen",()=>
        {
            var direction=commandHost.Dock==DockStyle.Right
                ? ToolStripDropDownDirection.Left : ToolStripDropDownDirection.AboveLeft;
            more.Show(commands,moreButtonAnchor(),direction);
        });
        Point moreButtonAnchor()
        {
            var button=commands.Controls[commands.Controls.Count-1];
            return new Point(button.Left,button.Top);
        }
        commands.Controls.Add(moreButton);
        commandHost.Controls.Add(commands);
        bool layingOutCommands=false;
        void LayoutCommands()
        {
            if(layingOutCommands||WindowState==FormWindowState.Minimized)return;
            layingOutCommands=true;
            try
            {
                bool vertical=wideWindow;
                LayoutTitleActions();
                if(!vertical&&sidebarOpen)ToggleTransactionSidebar();
                int inset=LogicalToDeviceUnits(6);
                int gap=LogicalToDeviceUnits(4);
                var icon=commands.Controls[0].Size;
                commandHost.Dock=vertical?DockStyle.Right:DockStyle.None;
                if(vertical)
                {
                    // Docking runs in reverse z-order. Undo compact BringToFront so the
                    // list fills only the space remaining beside the vertical strip.
                    if(Controls.Contains(commandHost) && Controls.GetChildIndex(commandHost)<Controls.GetChildIndex(transactionList))
                        Controls.SetChildIndex(commandHost,Controls.GetChildIndex(transactionList));
                    commandHost.Width=icon.Width+4*inset;
                }

                commands.SuspendLayout();
                categoriesButton.Visible=refreshButton.Visible=vertical;
                int buttonCount=vertical?7:5;
                commands.FlowDirection=vertical?FlowDirection.TopDown:FlowDirection.LeftToRight;
                commands.Padding=new Padding(inset);
                foreach(Control command in commands.Controls)
                command.Margin=vertical?new Padding(0,0,0,gap):new Padding(0,0,gap,0);
                commands.Size=vertical
                ? new Size(icon.Width+2*inset,buttonCount*(icon.Height+gap)+2*inset)
                : new Size(buttonCount*(icon.Width+gap)+2*inset,icon.Height+2*inset);
                int bottomGap=LogicalToDeviceUnits(12);
                if(vertical)
                {
                    commands.Location=new Point(inset,Math.Max(inset,(commandHost.Height-commands.Height)/2));
                }
                else
                {
                    commandHost.Bounds=new Rectangle((ClientSize.Width-commands.Width)/2,
                        ClientSize.Height-commands.Height-bottomGap,commands.Width,commands.Height);
                    commands.Location=Point.Empty;
                    commandHost.BringToFront();
                }
                transactionList.SetBottomInset(vertical?0:commands.Height+bottomGap+inset);
                commands.BackColor=Theme.Surface;
                using var outline=ExportDesign.Round(new RectangleF(0,0,commands.Width,commands.Height),inset*2);
                var previous=commands.Region;
                commands.Region=new Region(outline);
                previous?.Dispose();
                var hostRegion=commandHost.Region;
                commandHost.Region=vertical?null:new Region(outline);
                hostRegion?.Dispose();
                commands.ResumeLayout();
                commandHost.Invalidate(true);
            }
            finally { layingOutCommands=false; }
        }
        void RelayoutCommands()
        {
            LayoutCommands();
            PerformLayout();
            LayoutCommands();
        }
        void ScheduleCommandLayout()
        {
            if(IsHandleCreated&&!IsDisposed)BeginInvoke((Action)RelayoutCommands);
        }
        commandHost.SizeChanged+=(_,_)=>LayoutCommands();
        HandleCreated+=(_,_)=>ScheduleCommandLayout();
        ResizeEnd+=(_,_)=>ScheduleCommandLayout();
        ClientSizeChanged+=(_,_)=>LayoutCommands();
        Resize+=(_,_)=>ScheduleCommandLayout();
        Shown+=(_,_)=>LayoutCommands();
        BalanceChanged+=()=>{
            foreach(Control command in commands.Controls)
                command.Enabled=!IsLocked||command==moreButton;
            LayoutTitleActions();
            sidebarCommand.Enabled=!IsLocked;
            sidebarCommand.Invalidate();
            sendButton.Enabled=!IsLocked&&SelectedAccount?.Currency=="EUR";
            searchButton.Badge=bookingFilters.Count;inboxButton.Badge=AttentionCount();commands.BackColor=Theme.Surface;commands.Invalidate(true);
        };
        Disposed+=(_,_)=>more.Dispose();
        toolbar.Controls.Add(filterPills);
        var resetFilters=new LinkLabel{Text="Filter zurücksetzen",AutoSize=true,Margin=new Padding(0,7,0,0),LinkColor=ExportDesign.Accent,LinkBehavior=LinkBehavior.HoverUnderline};resetFilters.LinkClicked+=(_,_)=>{bookingFilters.Clear();seriesEntries=null;RefreshFilterPills();RefreshEntries();};filterSummary.Controls.Add(filterResult);filterSummary.Controls.Add(resetFilters);toolbar.Controls.Add(filterSummary);
        BalanceChanged += () => Invalidate(true);
        KeyPreview=true;
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Menu&&Preferences.RoundBalances)RefreshEntries();};
        KeyUp+=(_,e)=>{if(e.KeyCode==Keys.Menu&&Preferences.RoundBalances)RefreshEntries();};
        transactionList.OpenEntry += OpenEntryDetail;transactionList.RenameMerchant+=RenameMerchant;transactionList.CreateMerchantRule+=SaveMerchantRuleFromEntry;transactionList.ResetMerchant+=entry=>SetMerchantOverride(entry,null);
        transactionList.ToggleRead += entry => {
            var index = data.Entries.FindIndex(e => e.Id == entry.Id && e.AccountId == entry.AccountId);
            if (index < 0 || !Unlocked) return;
            data.Entries[index] = entry with { Read = !entry.Read }; Save(); RefreshEntries();
        };
        status.TextChanged+=(_,_)=>status.Visible=!string.IsNullOrWhiteSpace(status.Text)&&status.Text is not ("Entsperrt" or "Gesperrt" or "DEMO · Beispieldaten")&&!status.Text.StartsWith("Mit deinem")&&!status.Text.StartsWith("Gesperrt ·");
        toolbar.BackColor=Color.Transparent;
        sidebarHost.Controls.Add(transactionSidebar);
        Controls.Add(transactionList); Controls.Add(sidebarHost); Controls.Add(toolbar); Controls.Add(commandHost); Controls.Add(status); Controls.Add(header);
        LayoutCommands();
        accounts.SelectedIndexChanged += (_, _) => { unifiedAccounts = false; RefreshEntries(); }; search.TextChanged += (_, _) => {searchSuggestions.Visible=headerLayers.Search&&search.TextLength==0&&searchSuggestions.Controls.Count>0;RefreshEntries(updateSuggestions:false);};
        if (demo) { data = DemoData.Create(); password = null; Populate(); status.Text = "DEMO · Beispieldaten"; }
        else { status.Text = "Gesperrt · Zum Entsperren auf … klicken"; balance.Text = "Willkommen"; }
        refreshTimer.Tick += (_, _) => { if (Unlocked && !bankBusy) RefreshBankInBackground(); };
        Disposed += (_, _) => {refreshTimer.Dispose();logoCancellation?.Cancel();};
        Disposed += (_, _) => themeWallpaper?.Dispose();
        ApplyPreferences();

        InitializeTodo();
        if(storageDirectory==null&&!demo){InitializeWindowsIntegration();InitializeAutomation();}
    }
    static Button Button(string text, Action action)
    { var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(28,28), Height = 28, FlatStyle = FlatStyle.Flat, Margin = new Padding(0,0,4,0) }; b.FlatAppearance.BorderSize = 0; b.Click += (_, _) => action(); return b; }
    Account? SelectedAccount => accounts.SelectedItem as Account;
    bool Unlocked => !forceLockPending && (demo || password != null);
    internal bool IsLocked => !Unlocked;
    internal string UnlockActionText => NeedsSetup ? "Einrichten" : "Entsperren";
    internal void RequestUnlock() { OpenMainWindow(); }
    internal void UnlockVault(string value) { var loaded = store.Load(value); data = loaded; password = value; Populate(); }
    bool RequireUnlocked()
    { if (bankBusy) { MessageBox.Show(this, "Bitte den laufenden Bankvorgang abschließen."); return false; } if (Unlocked) return true; Unlock(); return Unlocked; }
    void Populate()
    {
        ApplyMerchantRules();recurringCache.Clear();alertsByAccount.Clear();
        for(int i=0;i<data.Accounts.Count;i++) {
            var account=data.Accounts[i];
            if(string.IsNullOrEmpty(account.BankName))data.Accounts[i]=account with { BankName=data.Connections.FirstOrDefault(c=>c.Id==account.ConnectionId)?.Name };
        }
        bool all=unifiedAccounts;
        var id = SelectedAccount?.Id; accounts.DataSource = null; accounts.Items.Clear(); accounts.DisplayMember = nameof(Account.Name);
        accounts.Items.AddRange(data.Accounts.Cast<object>().ToArray());
        if (data.Accounts.Count > 0) accounts.SelectedIndex = Math.Max(0, data.Accounts.FindIndex(a => a.Id == id));
        unifiedAccounts=all;
        RefreshEntries();
    }
    internal IReadOnlyList<Account> FlyoutAccounts() => Unlocked ? data.Accounts : Array.Empty<Account>();
    internal bool AllAccountsSelected => unifiedAccounts;
    internal int SelectedAccountIndex => accounts.SelectedIndex;
    internal decimal? CurrentBalance => IsLocked ? null : unifiedAccounts ? BalancePresentation.Aggregate(data.Accounts)==null?null:data.Accounts.Sum(DisplayAmount) : SelectedAccount?.BalanceKnown == true ? DisplayAmount(SelectedAccount) : null;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal RecurringSummary CurrentRecurring { get; private set; } = RecurringSummary.Unknown;
    internal bool NeedsSetup => !demo && !store.Exists;
    internal bool BalancesHidden => hiddenBalance || !Unlocked;
    internal event Action? BalanceChanged;
    internal event Action? NewBookings;
    internal void SelectFlyoutAccount(int index) { if (bankBusy) return; seriesEntries=null; unifiedAccounts = false; if (index >= 0 && index < accounts.Items.Count) accounts.SelectedIndex = index; RefreshEntries(); }
    internal void SelectAllAccounts() { if (bankBusy) return; seriesEntries=null; unifiedAccounts = true; RefreshEntries(); }
    internal void OpenSettings() { if(!RequireUnlocked())return; using var settings = new SettingsWindow(this); settings.ShowDialog(this); }
    internal void BackupFromSettings() => Backup();
    internal void RestoreFromSettings() => Restore();
    internal void AddBankFromSettings() => AddBank();
    internal void UnlockFromSettings() => Unlock();
    internal void ApplyPreferences()
    {
        ThemeStyling.Use(Preferences);
        var theme=Theme;themeWallpaper?.Dispose();themeWallpaper=theme.Image(ClientSize.Width/(DeviceDpi/96f)>=594?"wallpaperWide":"wallpaper")??theme.Image("wallpaper");BackColor=theme.Surface;ForeColor=theme.Ink;Padding=theme.Border!=null?new Padding(3):Padding.Empty;
        void Style(Control root){foreach(Control control in root.Controls){if(control is not BalanceCard){control.BackColor=control is Panel or UserControl or HeaderIcon or FilterPill or Label or BookingRow or DateHeading?Color.Transparent:theme.Surface;control.ForeColor=theme.Ink;if(control is HeaderIcon icon){icon.Tint=theme.Secondary;icon.TextMode=!theme.GlyphControls;}}Style(control);}}
        Style(this);
        recurringCache.Clear();alertsByAccount.Clear();
        ConfigureWindowsIntegration();
        showCategories = Preferences.ShowCategories;
        refreshTimer.Stop();
        if (Preferences.RefreshMinutes is > 0 and <= 360) { refreshTimer.Interval = Preferences.RefreshMinutes * 60000; refreshTimer.Start(); }
        RefreshEntries();
    }
    internal void OpenMainWindow() {
        Show(); WindowState=FormWindowState.Normal;FitWindowToDisplay();Activate();
        if(IsLocked && !unlockQueued && !unlocking) {
            unlockQueued=true;BeginInvoke(new Action(()=>{unlockQueued=false;if(IsLocked&&!unlocking)Unlock();}));
        }
    }
    internal void RefreshFromFlyout() { RefreshBank(); }
    internal void OpenTransferFromFlyout() { OpenMainWindow(); Transfer(); }
    void RefreshSearchSuggestions()
    {
        if(IsLocked)return;
        var selectedId=SelectedAccount?.Id;
        var entries=data.Entries.Where(entry=>unifiedAccounts||entry.AccountId==selectedId)
            .OrderByDescending(entry=>entry.Date).Take(1000).ToArray();
        var suggestions=new AutoCompleteStringCollection();
        suggestions.AddRange(entries.Select(entry=>entry.Merchant).Where(name=>!string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Take(150)
            .Concat(BalancesHidden?Array.Empty<string>():entries.Select(entry=>entry.Amount.ToString("N2")).Distinct().Take(150))
            .ToArray());
        search.AutoCompleteCustomSource=suggestions;
        foreach(Control control in searchSuggestions.Controls.Cast<Control>().ToArray())control.Dispose();
        var merchant=entries.FirstOrDefault(entry=>!string.IsNullOrWhiteSpace(entry.Merchant))?.Merchant;
        var amount=BalancesHidden?null:entries.FirstOrDefault()?.Amount.ToString("N2");
        foreach(var (label,value) in new[]{("Händler",merchant),("Betrag",amount)})
        {
            if(string.IsNullOrWhiteSpace(value))continue;
            searchSuggestions.Controls.Add(Button(label+": "+value,()=>
            {
                search.Text=value;
                search.SelectionStart=search.TextLength;
                search.Focus();
            }));
        }
        searchSuggestions.Visible=headerLayers.Search&&search.TextLength==0&&searchSuggestions.Controls.Count>0;
    }
    void RefreshFilterPills(){foreach(var pill in filterPills.Controls.OfType<FilterPill>()){pill.Selected=pill.Tag is BookingFilter f&&(f==BookingFilter.All?bookingFilters.Count==0:bookingFilters.Contains(f));pill.Invalidate();}Invalidate(true);}
    void SetHeaderLayers(HeaderLayers value)
    {
        if(!value.Filter)seriesEntries=null;
        bool closingSearch = headerLayers.Search && !value.Search;
        Controls.Find("HeaderTools",true).Single().Visible=value.Search||value.Filter;
        headerLayers = value; search.Parent!.Visible = value.Search; searchSuggestions.Visible=false; filterPills.Visible = value.Filter; filterSummary.Visible=value.Filter;
        if (closingSearch){search.Clear();search.AutoCompleteCustomSource=null;}
        if(value.Search){RefreshSearchSuggestions();search.Focus();}
        Invalidate(true);
    }
    void RefreshEntries(bool updateSuggestions=true)
    {
        var account = SelectedAccount;
        var today = DateOnly.FromDateTime(DateTime.Today);
        if(recurringDate!=today) {recurringCache.Clear();alertsByAccount.Clear();recurringDate=today;}
        RecurringSummary Summary(Account a) {
            if(!recurringCache.TryGetValue(a.Id,out var summary))recurringCache[a.Id]=summary=CalculateRecurring(data.Entries,a,today);
            return summary;
        }
        var perAccount=data.Accounts.Where(a=>unifiedAccounts || a.Id==account?.Id)
            .ToDictionary(a=>a.Id,Summary);
        if(unifiedAccounts && BalancePresentation.Aggregate(data.Accounts)!=null) {
            var summaries=perAccount.Values.ToList();
            // An account with no history is unknown; do not treat it as zero obligations.
            CurrentRecurring=summaries.Count>0 && summaries.All(s=>s.Outstanding.HasValue)
                ? new(summaries.Sum(s=>s.Outstanding!.Value),summaries.Any(s=>s.BankFee.HasValue)?summaries.Sum(s=>s.BankFee??0):null,null,summaries.SelectMany(s=>s.Payments).ToArray())
                : RecurringSummary.Unknown;
        } else CurrentRecurring=!unifiedAccounts && account!=null?perAccount[account.Id]:RecurringSummary.Unknown;
        EstimatedAvailable=IsLocked||unifiedAccounts?null:BalancePresentation.AvailableAfterAutomaticSavings(account,data.Entries,CurrentRecurring);
        balance.Text = account == null ? "Kein Konto eingerichtet" : hiddenBalance ? "••••••" : !account.BalanceKnown ? "Saldo noch nicht abgerufen" : UiFormat.Money(DisplayAmount(account), account.Currency);
        if (unifiedAccounts) balance.Text = hiddenBalance ? "••••••" : data.Accounts.Count > 0 && data.Accounts.All(a => a.BalanceKnown) && data.Accounts.Select(a => a.Currency).Distinct().Count() == 1 ? UiFormat.Money(data.Accounts.Sum(DisplayAmount), data.Accounts[0].Currency) : "--,--";
        if (IsLocked) balance.Text = NeedsSetup ? "Willkommen" : "Gesperrt";
        balance.ForeColor = BalancePresentation.Create(CurrentBalance, Preferences).Ink;
        var fixedMerchants=perAccount.SelectMany(pair=>pair.Value.Payments.Select(p=>(pair.Key,p.Merchant))).ToHashSet();
        var entries = BookingFilters.Select(data.Entries,account?.Id,unifiedAccounts,bookingFilters,search.Text,fixedMerchants,CategoryLabel);
        if(sidebarCategory is {} category)entries.RemoveAll(e=>e.Category!=category);
        if(seriesEntries is {} series)entries.RemoveAll(entry=>!series.Contains((entry.AccountId,entry.Id)));
        var currencies=entries.Select(e=>e.Currency).Distinct().ToArray();
        filterResult.Text=$"{entries.Count} Umsätze"+(BalancesHidden||currencies.Length!=1?"":" · "+UiFormat.Money(entries.Sum(e=>e.Amount),currencies[0]));
        if(RoundDisplay)entries=entries.Select(e=>e with{RoundedDisplay=true}).ToList();
        transactionList.Populate(entries, BalancesHidden, showCategories, Preferences.PendingAsPill,Theme,
            key=>CategorySymbol(key) is {} symbol?symbol+" "+CategoryLabel(key):CategoryLabel(key),CategoryTint);
        if(!Preferences.RemoteMerchantLogos)logoCancellation?.Cancel();else LoadRemoteLogos(entries);
        sidebarHost.Visible=sidebarOpen&&!IsLocked;
        UpdateTransactionSidebar();
        if(updateSuggestions&&headerLayers.Search)RefreshSearchSuggestions();
        BalanceChanged?.Invoke();
    }
    void Unlock() {
        if(unlocking)return;
        unlocking=true;try { UnlockCore(); } finally {unlocking=false;}
    }
    void UnlockCore()
    {
        if (bankBusy) return;
        if (demo) { MessageBox.Show(this, "Der Demo-Modus verwendet nur Beispieldaten im Arbeitsspeicher."); return; }
        if (!store.Exists) { RunFirstSetup(); return; }
        int epoch=Volatile.Read(ref securityEpoch);

        if(HelloEnabled) {
            try {
                string helloPassword=Hello.Unlock(Handle);
                if(epoch!=Volatile.Read(ref securityEpoch))return;
                UnlockVault(helloPassword);status.Text="";
                if(Preferences.LoadTransactionsOnStart)RefreshBankInBackground();
                return;
            } catch(Exception error) when(error is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or OperationCanceledException) {
                if(epoch!=Volatile.Read(ref securityEpoch))return;

            }
        }
        string? TryUnlock(string value,bool enroll) {
            if(epoch!=Volatile.Read(ref securityEpoch))return "Die Sitzung wurde gesperrt. Bitte erneut öffnen.";
            try { UnlockVault(value); if(epoch!=Volatile.Read(ref securityEpoch)){Lock();return "Die Sitzung wurde gesperrt.";} }
            catch(System.Security.Cryptography.CryptographicException){return "Falsches Master-Passwort oder beschädigter Tresor. Wenn das Passwort stimmt, kann die Sicherung vault.sbw.previous im Tresorordner helfen.";}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException){return "Der Tresor konnte nicht gelesen werden.";}
            if(enroll&&!HelloEnabled) {
                try{Hello.Enable(value,Handle);if(epoch!=Volatile.Read(ref securityEpoch)){Hello.Disable();return "Die Sitzung wurde gesperrt.";}}
                catch(Exception e) when(e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or OperationCanceledException){if(!HelloVault.Canceled(e))MessageBox.Show(this,"Entsperrt. Windows Hello konnte nicht eingerichtet werden. Du kannst es später unter Einstellungen → Sicherheit erneut versuchen.","Windows Hello");}
            }
            return null;
        }
        string? TryHello(){try{var value=Hello.Unlock(Handle);return TryUnlock(value,false);}catch(Exception e) when(e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or OperationCanceledException){return HelloVault.Canceled(e)?"Windows Hello abgebrochen. Nutze dein Passwort.":"Windows Hello nicht verfügbar. Nutze dein Passwort.";}}
        using var dialog=new UnlockDialog(HelloEnabled,TryUnlock,TryHello);
        var result=dialog.ShowDialog(this);
        if(dialog.ResetRequested) {
            ResetLocalData();
            return;
        }
        if(result==DialogResult.OK&&epoch==Volatile.Read(ref securityEpoch)&&Unlocked){status.Text="";if(Preferences.LoadTransactionsOnStart)RefreshBankInBackground();}
    }

    internal void RunFirstSetup()
    {
        using var wizard = new BankSetupWindow(new YaxiSettings(false), true);
        if (wizard.ShowDialog(this) != DialogResult.OK) return;
        if (wizard.DemoRequested) { demo = true; Text="simplebanking · DEMO"; Preferences=new(){Ephemeral=true};data = DemoData.Create(); Populate(); status.Text = "DEMO · Beispieldaten"; return; }
        if (wizard.RestoreRequested) { RestoreInitialBackup(); return; }
        if (wizard.Connection == null || wizard.MasterPassword is not { } masterPassword) return;
        var nextData = new BankData { Yaxi = new YaxiSettings(false) };
        nextData.Connections.Add(wizard.Connection); nextData.Accounts.AddRange(wizard.Accounts);
        if(wizard.AvailableTanMethods.Count>0)nextData.OfferedTanMethods[wizard.Connection.Id]=wizard.AvailableTanMethods;
        store.Save(nextData, masterPassword);
        data = nextData; password = masterPassword; Populate(); RefreshBankRange(null,true,wizard.Accounts.ToArray());
    }
    public void Lock()
    {
        Interlocked.Increment(ref securityEpoch);
        aiCategoryCancellation?.Cancel();aiCategoryQueue.Clear();
        todoCancellation?.Cancel();
        logoCancellation?.Cancel();
        if (bankBusy) { MessageBox.Show(this, "Bitte den laufenden Bankvorgang zuerst abschließen."); return; }
        if (demo) { Hide(); return; }
        SetHeaderLayers(default);
        foreach(var form in OwnedForms.Where(form=>form is not SidebarWindow).ToArray()){form.Close();if(!form.IsDisposed&&form is TransactionDetails)form.Dispose();}
        bankReadAccess.Clear();password = null; data = new(); sidebarCategory=null; Populate(); balance.Text = "Gesperrt"; status.Text = "Gesperrt";
    }
    void Save() { if (!demo && password != null) store.Save(data, password); ScheduleTodo(); }
    void Transfer() => EditTransfer(SelectedAccount is {} account?data.Drafts.LastOrDefault(d=>d.AccountId==account.Id):null);
    void OpenEntryDetail(Entry entry)
    {
        entry=entry with{RoundedDisplay=false};
        var detailSnapshot=entry;
        using var detail = new TransactionDetails(entry, BalancesHidden, changed => {
            var index = data.Entries.FindIndex(e => e.Id == changed.Id && e.AccountId == changed.AccountId);
            if (index < 0 || !Unlocked) return;
            var previous=data.Entries[index];
            data.Entries[index] = TodoSync.MergeDetail(previous,changed,detailSnapshot) with {CategoryManual=changed.Category!=entry.Category || changed.CategoryManual};
            try{Save();}catch{data.Entries[index]=previous;throw;}detailSnapshot=changed;recurringCache.Clear();alertsByAccount.Clear();RefreshEntries();
        }, SetMerchantLogo,SaveMerchantRuleFromEntry,()=>demo?"Demo · Erinnerung bleibt lokal.":data.ToDo.Enabled?"Wird mit Microsoft To Do abgeglichen.":"Erinnerung bleibt in simplebanking.",CategoryChoices(),AssignRecurringFromDetails,RememberCategory,RenameMerchant,()=>OpenDashboard(4));
        detail.ShowDialog(this);
    }
    void Dashboard(){if(sidebarOpen&&!IsLocked)ShowSidebarDashboard(0);else OpenDashboard();}
    void ExportCsv()
    {
        if (!RequireUnlocked() || SelectedAccount is not { } a) return;
        using var dialog = new SaveFileDialog { Filter = "CSV-Datei|*.csv", FileName = "umsaetze.csv" }; if (dialog.ShowDialog(this) != DialogResult.OK) return;
        static string Field(string s) => "\"" + ((s.Length > 0 && "=+-@\t\r".Contains(s[0])) ? "'" + s : s).Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { "Datum;Empfänger;Verwendungszweck;Kategorie;Betrag;Währung;Notiz" };
        lines.AddRange(data.Entries.Where(e => e.AccountId == a.Id).OrderByDescending(e => e.Date).Select(e => string.Join(";", new[] {
            Field(e.Date.ToString("yyyy-MM-dd")), Field(e.Merchant), Field(e.Purpose), Field(CategoryLabel(e.Category)), e.Amount.ToString(CultureInfo.GetCultureInfo("de-DE")), Field(e.Currency), Field(e.Note) })));
        File.WriteAllLines(dialog.FileName, lines, new System.Text.UTF8Encoding(true)); status.Text = "CSV exportiert · Die Exportdatei ist unverschlüsselt.";
    }
    void Backup()
    {
        if (!RequireUnlocked()) return;
        var p = password ?? Prompt("Sicherungspasswort", "Passwort für die Demo-Sicherung (mindestens 6 Zeichen)", true); if (p == null || p.Length < 6) return;
        using var dialog = new SaveFileDialog { Filter = "Verschlüsselte Sicherung|*.sbw", FileName = "simplebanking-backup.sbw" }; if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { EncryptedStore.WriteBackup(dialog.FileName,data,p); status.Text = "Verschlüsselte Sicherung erstellt."; }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { MessageBox.Show(this,"Sicherung konnte nicht vollständig gespeichert werden. Eine bestehende Sicherung wurde nicht ersetzt."); }
    }
    void Restore()
    {
        if (!RequireUnlocked()) return;
        using var dialog = new OpenFileDialog { Filter = "Verschlüsselte Sicherung|*.sbw" }; if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var p = Prompt("Sicherung öffnen", "Passwort der Sicherung", true); if (p == null) return;
        try
        {
            var restored = EncryptedStore.Decrypt(File.ReadAllBytes(dialog.FileName), p);
            if (MessageBox.Show(this, $"{restored.Accounts.Count} Konten und {restored.Entries.Count} Buchungen ersetzen den aktuellen Bestand. Fortfahren?", "Wiederherstellen", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            if (!demo && password != null) store.Save(restored, password);
            data = restored; Populate(); status.Text = "Sicherung wiederhergestellt.";
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { MessageBox.Show(this, "Sicherung ungültig, beschädigt oder Passwort falsch. Vorhandene Daten wurden nicht ersetzt."); }
    }
    void RestoreInitialBackup()
    {
        if (store.Exists || bankBusy) return;
        using var dialog = new OpenFileDialog { Filter = "Verschlüsselte Sicherung|*.sbw" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var p = Prompt("Sicherung öffnen", "Passwort der Sicherung", true); if (p == null) return;
        try {
            var restored = EncryptedStore.Decrypt(File.ReadAllBytes(dialog.FileName), p);
            store.Save(restored, p); data = restored; password = p; Populate(); status.Text = "Sicherung wiederhergestellt.";
        } catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) {
            MessageBox.Show(this, "Sicherung ungültig, beschädigt oder Passwort falsch.");
        }
    }
    internal string? Prompt(string title, string label, bool secret = false, string value = "")
    {
        using var f = new Form { Text = title, Width = 490, Height = 195, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false };
        var box = new TextBox { Left = 18, Top = 50, Width = 435, UseSystemPasswordChar = secret, Text = value };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 270, Top = 95, Width = 85 };
        var cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, Left = 365, Top = 95, Width = 88 };
        f.Controls.AddRange([new Label { Text = label, Left = 18, Top = 18, Width = 435 }, box, ok, cancel]); f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }
}
