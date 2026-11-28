namespace SimpleBanking;

internal sealed partial class MainWindow
{
    readonly FlowLayoutPanel transactionSidebar = new()
    {
        Dock=DockStyle.Left,Width=220,AutoScroll=true,FlowDirection=FlowDirection.TopDown,
        WrapContents=false,Padding=new Padding(10),Visible=false
    };
    string? sidebarCategory;
    bool sidebarOpen;
    DashboardWindow? sidebarDashboard;
    TransferWindow? sidebarTransfer;

    void OpenSidebarTransfer(Account account,TransferDraft? initial)
    {
        CloseSidebarDashboard();
        var form=new TransferWindow(account,initial,demo)
        {
            TopLevel=false,FormBorderStyle=FormBorderStyle.None,Dock=DockStyle.Fill,MinimumSize=Size.Empty
        };
        sidebarTransfer=form;
        void Complete()
        {
            CloseSidebarDashboard();
            CommitTransfer(form);
        }
        form.EmbeddedCompleted+=Complete;
        form.AddEmbeddedNavigation(CloseSidebarDashboard,()=>
        {
            sidebarTransfer=null;
            form.EmbeddedCompleted-=Complete;
            form.Hide();
            Controls.Remove(form);
            form.Dock=DockStyle.None;
            form.TopLevel=true;
            form.FormBorderStyle=FormBorderStyle.Sizable;
            form.ClientSize=new Size(480,590);
            transactionList.Visible=!IsLocked;
            using(form)
                if(form.ShowDialog(this)==DialogResult.OK)CommitTransfer(form);
        });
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
        if (IsLocked) return;
        sidebarOpen = !sidebarOpen;
        if (sidebarOpen && !wideWindow) ToggleWindowWidth();
        else FitWindowToDisplay();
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
        void Heading(string title) => transactionSidebar.Controls.Add(DashboardWindow.Label(title,14,true));
        Button Action(string title,Action run,bool selected=false)
        {
            var button = Button(title,run);
            button.Width=185;
            button.AutoSize=false;
            button.TextAlign=ContentAlignment.MiddleLeft;
            button.UseMnemonic=false;
            if(selected) button.ForeColor=Theme.Accent;
            transactionSidebar.Controls.Add(button);
            return button;
        }

        Heading("Konten");
        var oldest = data.Accounts.Count>0 && data.Accounts.All(a=>a.BalanceFetchedAt.HasValue)
            ? data.Accounts.Min(a=>a.BalanceFetchedAt) : null;
        string allBalance=oldest.HasValue && !BalancesHidden && BalancePresentation.Aggregate(data.Accounts) is {} total
            ? " · "+UiFormat.Money(total,data.Accounts[0].Currency) : "";
        AcceptAccountDrop(Action("Alle Konten"+allBalance,SelectAllAccounts,unifiedAccounts),null);
        if(oldest.HasValue && !BalancesHidden)
            transactionSidebar.Controls.Add(DashboardWindow.Label("Ältester Abruf "+oldest.Value.ToLocalTime().ToString("g"),11));
        void AccountRow(Account account)
        {
            string amount=!BalancesHidden && account.BalanceKnown ? " · "+UiFormat.Money(account.Balance,account.Currency) : "";
            var button=Action(account.Name+amount,()=>SelectFlyoutAccount(data.Accounts.FindIndex(item=>item.Id==account.Id)),
                !unifiedAccounts&&SelectedAccount?.Id==account.Id);
            if(Theme.BankLogos)
            {
                var logo=BankArtwork.LoadLogo(account,18);
                button.Image=logo;button.TextImageRelation=TextImageRelation.ImageBeforeText;
                button.Disposed+=(_,_)=>logo?.Dispose();
            }
            SetupAccountActions(button,account);
        }
        foreach(var group in data.AccountGroups)
        {
            var members=data.Accounts.Where(account=>account.GroupId==group.Id).ToArray();
            string amount=!BalancesHidden&&BalancePresentation.Aggregate(members) is {} sum?" · "+UiFormat.Money(sum,members[0].Currency):"";
            string prefix=group.Collapsed?"▸ ":"▾ ";
            var groupButton=Action(prefix+group.Name+amount,()=>CommitGroups(data.Accounts,
                data.AccountGroups.Select(item=>item.Id==group.Id?item with{Collapsed=!item.Collapsed}:item).ToList()));
            SetupGroupActions(groupButton,group);
            if(!group.Collapsed)foreach(var account in members)AccountRow(account);
        }
        foreach(var account in data.Accounts.Where(account=>!data.AccountGroups.Any(group=>group.Id==account.GroupId)))AccountRow(account);
        Heading("Kategorien");
        void Filter(string? key) {CloseSidebarDashboard();sidebarCategory=key;RefreshEntries();}
        Action("Alle Kategorien",()=>Filter(null),sidebarCategory==null);
        foreach(var pair in CategoryChoices().OrderBy(pair=>pair.Value))
            Action(pair.Value,()=>Filter(pair.Key),sidebarCategory==pair.Key);
        Heading("Auswertungen");
        Action("Money Mass Index",()=>ShowSidebarDashboard(0));
        Action("Fixkosten",()=>ShowSidebarDashboard(5));
        Action("Abos & Verträge",()=>ShowSidebarDashboard(1));
        Action("Ausgabenkalender",()=>ShowSidebarDashboard(2));
        Action("Geld-Alter",()=>ShowSidebarDashboard(3));
        Heading("Geld senden");
        Action("Überweisung",Transfer);
        Action("Terminüberweisung",()=>EditTransfer(null,scheduled:true));
        Action("Vorlagen",OpenPaymentTemplates);
        transactionSidebar.ResumeLayout();
        transactionSidebar.AutoScrollPosition=new Point(0,scroll);
    }
}
