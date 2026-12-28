namespace SimpleBanking;

internal sealed partial class MainWindow
{
    sealed class SidebarWindow : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    readonly Panel sidebarHost = new()
    {
        Name="DockedSidebar", Dock=DockStyle.Left, Width=220, Visible=false
    };
    readonly FlowLayoutPanel transactionSidebar = new()
    {
        Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,
        WrapContents=false,Padding=new Padding(10)
    };
    string? sidebarCategory;
    bool sidebarOpen;
    readonly HashSet<string> collapsedSidebarSections=[];
    DashboardWindow? sidebarDashboard;
    TransferWindow? sidebarTransfer;

    void OpenSidebarTransfer(Account account,TransferDraft? initial,TransferDraft? loadedDraft)
    {
        CloseSidebarDashboard();
        var form=new TransferWindow(account,initial,demo,this)
        {
            TopLevel=false,FormBorderStyle=FormBorderStyle.None,Dock=DockStyle.Fill,MinimumSize=Size.Empty
        };
        sidebarTransfer=form;
        void Complete()
        {
            CloseSidebarDashboard();
            CommitTransfer(form,loadedDraft);
        }
        form.EmbeddedCompleted+=Complete;
        form.UseEmbeddedLayout();
        transactionList.Visible=false;
        Controls.Add(form);
        Controls.SetChildIndex(form,0);
        form.Show();
    }

    void ShowSidebarDashboard(int tab)
    {
        if (IsLocked) return;
        sidebarTransfer?.Dispose();
        sidebarTransfer=null;
        if (sidebarDashboard is not { IsDisposed:false })
        {
            sidebarDashboard=new DashboardWindow(this,tab)
            {
                TopLevel=false,FormBorderStyle=FormBorderStyle.None,Dock=DockStyle.Fill,MinimumSize=Size.Empty
            };
            Controls.Add(sidebarDashboard);
            Controls.SetChildIndex(sidebarDashboard,0);
            sidebarDashboard.Show();
        }
        else sidebarDashboard.ShowTab(tab);
        transactionList.Visible=false;
    }

    void CloseSidebarDashboard()
    {
        sidebarDashboard?.Dispose();
        sidebarDashboard=null;
        sidebarTransfer?.Dispose();
        sidebarTransfer=null;
        transactionList.Visible=!IsLocked;
    }

    internal void ToggleTransactionSidebar()
    {
        if(IsLocked||!wideWindow)return;
        sidebarOpen=!sidebarOpen;
        if (!sidebarOpen){sidebarCategory=null;CloseSidebarDashboard();}
        RefreshEntries();
    }

    void UpdateTransactionSidebar()
    {
        if (!sidebarOpen || IsLocked) return;
        var scroll = transactionSidebar.VerticalScroll.Value;
        transactionSidebar.BackColor=Theme.Surface;
        transactionSidebar.ForeColor=Theme.Ink;
        transactionSidebar.SuspendLayout();
        foreach (var control in transactionSidebar.Controls.Cast<Control>().ToArray()) control.Dispose();
        Button Action(string title,Action run,bool selected=false)
        {
            var button = Button(title,run);
            int indent=LogicalToDeviceUnits(23);
            button.Width=Math.Max(1,transactionSidebar.Width-transactionSidebar.Padding.Horizontal-indent-LogicalToDeviceUnits(16));
            button.Margin=new Padding(indent,0,0,2);
            button.AutoEllipsis=true;
            button.AutoSize=false;
            button.TextAlign=ContentAlignment.MiddleLeft;
            button.UseMnemonic=false;
            if(selected)
            {
                button.ForeColor=Theme.Accent;
                button.AccessibleDescription="Ausgewählt";
                button.Paint+=(_,e)=>
                {
                    int markerWidth=LogicalToDeviceUnits(3);
                    int inset=LogicalToDeviceUnits(5);
                    using var marker=new SolidBrush(Theme.Accent);
                    e.Graphics.FillRectangle(marker,0,inset,markerWidth,Math.Max(1,button.Height-2*inset));
                };
            }
            transactionSidebar.Controls.Add(button);
            return button;
        }

        void Section(string title,Action addRows)
        {
            bool collapsed=collapsedSidebarSections.Contains(title);
            Control[] rows=[];
            var heading=Action(title,()=>{});
            heading.Click+=(_,_)=>
            {
                collapsed=!collapsed;
                if(collapsed)collapsedSidebarSections.Add(title);
                else collapsedSidebarSections.Remove(title);
                transactionSidebar.SuspendLayout();
                UpdateHeading();
                foreach(var row in rows)row.Visible=!collapsed;
                transactionSidebar.ResumeLayout(true);
            };
            heading.Margin=new Padding(0,transactionSidebar.Controls.Count==1?0:LogicalToDeviceUnits(10),0,LogicalToDeviceUnits(3));
            heading.Font=Theme.Font(14,true);
            void UpdateHeading()
            {
                heading.Text=(collapsed?"▸  ":"▾  ")+title;
                heading.AccessibleName=title;
                heading.AccessibleDescription=collapsed?"Eingeklappt":"Ausgeklappt";
            }
            UpdateHeading();
            int first=transactionSidebar.Controls.Count;
            addRows();
            rows=transactionSidebar.Controls.Cast<Control>().Skip(first).ToArray();
            foreach(var row in rows)row.Visible=!collapsed;
        }

        Section("Konten",()=>
        {
            var oldest = data.Accounts.Count>0 && data.Accounts.All(a=>a.BalanceFetchedAt.HasValue)
                ? data.Accounts.Min(a=>a.BalanceFetchedAt) : null;
            string allBalance=!BalancesHidden && BalancePresentation.Aggregate(data.Accounts)!=null
                ? " · "+UiFormat.Money(data.Accounts.Sum(DisplayAmount),data.Accounts[0].Currency) : "";
            AcceptAccountDrop(Action("Alle Konten"+allBalance,SelectAllAccounts,unifiedAccounts),null);
            if(oldest.HasValue && !BalancesHidden)
                transactionSidebar.Controls.Add(DashboardWindow.Label("Ältester Abruf "+oldest.Value.ToLocalTime().ToString("g"),11));
            void AccountRow(Account account)
            {
                string amount=!BalancesHidden && account.BalanceKnown ? " · "+UiFormat.Money(DisplayAmount(account),account.Currency) : "";
                var button=Action(account.Name+amount,()=>SelectFlyoutAccount(data.Accounts.FindIndex(item=>item.Id==account.Id)),
                    !unifiedAccounts&&SelectedAccount?.Id==account.Id);
                if(Theme.BankLogos)
                {
                    int logoSize=LogicalToDeviceUnits(18);
                    int left=LogicalToDeviceUnits(7);
                    var logo=BankArtwork.LoadLogo(account,logoSize);
                    if(logo!=null)
                    {
                        button.Padding=new Padding(left+logoSize+LogicalToDeviceUnits(4),0,0,0);
                        button.Height=Math.Max(button.Height,logoSize+LogicalToDeviceUnits(8));
                        button.Paint+=(_,e)=>ArtworkDrawing.Draw(e.Graphics,logo,
                            new Rectangle(left,(button.Height-logoSize)/2,logoSize,logoSize));
                        button.Disposed+=(_,_)=>logo.Dispose();
                    }
                }
                SetupAccountActions(button,account);
            }
            foreach(var group in data.AccountGroups)
            {
                var members=data.Accounts.Where(account=>account.GroupId==group.Id).ToArray();
                string amount=!BalancesHidden&&BalancePresentation.Aggregate(members) is {} sum?" · "+UiFormat.Money(members.Sum(DisplayAmount),members[0].Currency):"";
                string prefix=group.Collapsed?"▸ ":"▾ ";
                var groupButton=Action(prefix+group.Name+amount,()=>CommitGroups(data.Accounts,
                    data.AccountGroups.Select(item=>item.Id==group.Id?item with{Collapsed=!item.Collapsed}:item).ToList()));
                SetupGroupActions(groupButton,group);
                if(!group.Collapsed)foreach(var account in members)AccountRow(account);
            }
            foreach(var account in data.Accounts.Where(account=>!data.AccountGroups.Any(group=>group.Id==account.GroupId)))AccountRow(account);
        });
        Section("Kategorien",()=>
        {
            void Filter(string? key) {CloseSidebarDashboard();sidebarCategory=key;RefreshEntries();}
            Action("Alle Kategorien",()=>Filter(null),sidebarCategory==null);
            foreach(var pair in CategoryChoices().OrderBy(pair=>pair.Value))
                Action(pair.Value,()=>Filter(pair.Key),sidebarCategory==pair.Key);
        });
        Section("Auswertungen",()=>
        {
            Action("Finanzstatus",()=>ShowSidebarDashboard(0));
            Action("Prognose",()=>ShowSidebarDashboard(7));
            Action("Fixkosten",()=>ShowSidebarDashboard(5));
            Action("Abos & Verträge",()=>ShowSidebarDashboard(1));
            Action("Ausgabenkalender",()=>ShowSidebarDashboard(2));
            Action("Geld-Alter",()=>ShowSidebarDashboard(3));
            Action("Lastschriften",()=>ShowSidebarDashboard(6));
        });
        var paymentHeading=DashboardWindow.Label("Geld senden",14,true);
        paymentHeading.Margin=new Padding(LogicalToDeviceUnits(28),LogicalToDeviceUnits(10),0,LogicalToDeviceUnits(3));
        transactionSidebar.Controls.Add(paymentHeading);
        Action("Überweisung",Transfer);
        Action("Terminüberweisung",()=>EditTransfer(null,scheduled:true));
        Action("Vorlagen",OpenPaymentTemplates);
        transactionSidebar.ResumeLayout();
        transactionSidebar.AutoScrollPosition=new Point(0,scroll);
    }
}
