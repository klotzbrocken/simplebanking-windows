using System.Globalization;
using System.Drawing.Drawing2D;
namespace SimpleBanking;
internal sealed record AnalysisSnapshot(string Name,Account[] Accounts,Entry[] Entries,decimal? Balance) {
    internal string Currency=>Accounts.FirstOrDefault()?.Currency??"EUR";
    internal bool Mixed=>Accounts.Select(a=>a.Currency).Distinct().Count()>1;
}
internal sealed partial class DashboardWindow : Form
{
    readonly MainWindow owner;
    readonly TabControl tabs=new(){Name="DashboardTabs",Dock=DockStyle.Fill,Multiline=true};
    readonly Panel page=new(){Dock=DockStyle.Fill,Padding=new Padding(20)};
    readonly Label footer=new(){
        Name="DashboardFooter", Dock=DockStyle.Bottom, Height=29,
        Padding=new Padding(16,0,16,0), TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true
    };
    AnalysisSnapshot snapshot;
    int active;
    string bucket="Abos",mode="Liste";
    DateOnly month=new(DateTime.Today.Year,DateTime.Today.Month,1);
    internal DashboardWindow(MainWindow owner,int tab=0) {
        this.owner=owner;snapshot=owner.AnalysisSnapshot();Text="simplebanking · Dashboard";ClientSize=new Size(840,620);MinimumSize=new Size(760,600);StartPosition=FormStartPosition.CenterParent;
        AutoScaleMode=AutoScaleMode.Dpi;AutoScaleDimensions=new SizeF(96,96);Font=new Font("Segoe UI",13,GraphicsUnit.Pixel);BackColor=Color.FromArgb(248,250,249);
        Icon=AppArtwork.CreateTrayIcon();Disposed+=(_,_)=>Icon?.Dispose();
        foreach(string name in new[]{"Finanzstatus","Abos & Verträge","Kalender","Geld-Alter","Regeln","Fixkosten","Lastschriften","Prognose"})
            tabs.TabPages.Add(new TabPage(name){UseVisualStyleBackColor=true});
        tabs.SelectedIndexChanged+=(_,_)=>{if(tabs.SelectedIndex>=0&&tabs.SelectedIndex!=active)ShowTab(tabs.SelectedIndex);};
        Controls.Add(tabs);Controls.Add(footer);
        owner.BalanceChanged+=Reload;Disposed+=(_,_)=>owner.BalanceChanged-=Reload;ShowTab(tab);
    }
    void Reload(){if(IsDisposed)return;if(owner.IsLocked){Close();return;}snapshot=owner.AnalysisSnapshot();ShowTab(active);}
    internal void ShowTab(int index) {
        active=index;page.SuspendLayout();foreach(Control c in page.Controls.Cast<Control>().ToArray())c.Dispose();
        if(tabs.SelectedIndex!=index)tabs.SelectedIndex=index;
        if(page.Parent!=tabs.TabPages[index])tabs.TabPages[index].Controls.Add(page);
        Text="simplebanking · Dashboard · "+snapshot.Name;
        var entries=index==2 ? snapshot.Entries.Where(owner.MonthClassification().Includes).ToArray() : index==3
            ? snapshot.Entries.Where(e=>Mmi.Kind(e)!="transfer").ToArray()
            : snapshot.Entries;
        int omitted=snapshot.Entries.Length-entries.Length;
        footer.Text=index is 0 or 2&&!snapshot.Mixed?(snapshot.Accounts.Length>1?"Ohne Vormerkungen, Sparraten und Überträge zwischen eigenen Konten":"Ohne Vormerkungen und Sparraten"):snapshot.Mixed||omitted==0?"":omitted==1
            ?"Ohne 1 Übertrag zwischen eigenen Konten":$"Ohne {omitted} Überträge zwischen eigenen Konten";
        if(snapshot.Mixed&&index!=6){page.Controls.Add(Label("Die Konten haben unterschiedliche Währungen. Bitte ein einzelnes Konto wählen.",14));page.ResumeLayout();return;}
        switch(index){case 0:FinancialStatus();break;case 7:ForecastPage();break;case 1:SubscriptionsPage();break;case 2:Calendar(entries);break;case 3:Age(entries);break;case 4:Rules();break;case 5:FixedCostsPage();break;case 6:page.Controls.Add(owner.CreateDirectDebitPanel(snapshot));break;}
        ThemeStyling.Apply(this);footer.BackColor=ThemeStyling.Current.Panel;page.ResumeLayout(true);
    }
    internal void ShowSubscriptionMode(string value){mode=value;ShowTab(1);}
    internal void ShowFixedCosts(){ShowTab(5);}
    internal static Button ActionButton(string text,Action action){var b=new Button{Text=text,UseMnemonic=false,AutoSize=true,Height=30,FlatStyle=FlatStyle.Flat,Padding=new Padding(7,3,7,3),Margin=new Padding(0,0,7,6)};b.FlatAppearance.BorderColor=Color.FromArgb(220,222,224);b.Click+=(_,_)=>action();return b;}
    internal static Label Label(string text,float size=13,bool bold=false)=>new(){Text=text,UseMnemonic=false,AutoSize=true,BackColor=Color.Transparent,Font=ThemeStyling.Current.Font(size,bold),Margin=new Padding(0,0,0,10)};
    FlowLayoutPanel Stack(){var s=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};page.Controls.Add(s);return s;}
    FlowLayoutPanel Header(string title,string subtitle,Control? right=null){var h=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Margin=Padding.Empty};var labels=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Margin=new Padding(0,0,20,12)};labels.Controls.Add(Label(title,20,true));labels.Controls.Add(Label(subtitle,12));h.Controls.Add(labels);if(right!=null)h.Controls.Add(right);return h;}
    List<Subscription> Candidates()=>snapshot.Accounts.SelectMany(a=>Subscriptions.ForAccount(snapshot.Entries,a,
        owner.CalculateRecurring(snapshot.Entries,a,DateOnly.FromDateTime(DateTime.Today)),owner.AnalysisRules,owner.AnalysisAssignments)).ToList();
    void SubscriptionsPage(){
        var all=Candidates();var items=all.Where(s=>s.Tab==bucket).ToList();var bar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=46,WrapContents=false,AutoScroll=true};
        foreach(var name in new[]{"Abos","Verträge","Sparen","Verbindlichkeiten"}){var b=ActionButton(name,()=>{bucket=name;ShowTab(1);});if(name==bucket)b.BackColor=ThemePalette.Blend(ThemeStyling.Current.Accent,ThemeStyling.Current.Surface,.2);bar.Controls.Add(b);}
        foreach(var name in new[]{"Kalender","Liste","Statistik"})bar.Controls.Add(ActionButton(name,()=>{mode=name;ShowTab(1);}));
        if(mode=="Kalender") {
            var charges=all.SelectMany(s=>s.Entries).DistinctBy(e=>e.AccountId+"/"+e.Id).ToList();
            foreach(var item in all.Where(s=>s.Cadence!=PaymentFrequency.Irregular)) {
                var contract=new RecurringPayment(item.Name,item.Id,item.LastAmount,0,0,item.Cadence,item.LastDate,item.Category,1,[],BillingDay:item.Entries.Select(e=>e.Date.Day).DefaultIfEmpty(item.LastDate.Day).Max());
                foreach(var date in BankCalendar.DueDates(contract,DateOnly.FromDateTime(DateTime.Today),month.AddMonths(1),BankCalendar.WeekendBookings(snapshot.Entries)))
                    charges.Add(new("forecast/"+item.Id+"/"+date,item.AccountId,date,-item.LastAmount,snapshot.Currency,item.Name,"Voraussichtliche Abbuchung","",Pending:true));
            }
            Calendar(charges);
        }
        else if(mode=="Statistik") {
            var stack=Stack();
            var selected=items.Select(item=>new RecurringPayment(item.Name,item.Id,item.Average,item.Entries.Count,
                item.Entries.Select(entry=>(entry.Date.Year,entry.Date.Month)).Distinct().Count(),item.Cadence,item.LastDate,item.Category,
                item.Confidence>=10?1:.5,item.Entries.Select(entry=>entry.Id).ToArray()));
            var stats=new SubscriptionStatistics(selected,snapshot.Currency);stack.Controls.Add(stats);stack.SizeChanged+=(_,_)=>stats.Width=Math.Max(400,stack.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-6);stats.Width=page.ClientSize.Width-60;
        } else {
            var list=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(0,12,0,0)};
            AddCostReview(list,all);
            bool shownPossible=false;
            foreach(var item in items.OrderBy(s=>s.Confidence<10)){
                if(item.Confidence<10&&!shownPossible){list.Controls.Add(Label("Mögliche "+bucket,12,true));shownPossible=true;}
                var row=new SubscriptionCard(item,snapshot.Currency,name=>{owner.SetRecurringAssignment(item.AccountId+"/"+item.Id,name);ShowTab(1);},
                    ()=>SubscriptionDetails(item),()=>owner.ShowSeriesEntries(item));list.Controls.Add(row);
            }
            if(items.Count==0)list.Controls.Add(Label("Keine "+bucket+" erkannt.",14));
            void ResizeRows(){foreach(Control c in list.Controls)c.Width=Math.Max(200,list.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-4);}list.SizeChanged+=(_,_)=>ResizeRows();ResizeRows();page.Controls.Add(list);

        }
        var summary=new TableLayoutPanel{Dock=DockStyle.Top,Height=54,ColumnCount=2,Padding=new Padding(12,6,12,6),BackColor=Color.FromArgb(235,238,235)};summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));summary.Controls.Add(Label(bucket+"\n"+UiFormat.Money(items.Sum(s=>s.Monthly),snapshot.Currency),12,true),0,0);var grand=Label("Monatl. Fixkosten\n"+UiFormat.Money(all.Sum(s=>s.Monthly),snapshot.Currency),12,true);grand.Dock=DockStyle.Fill;grand.TextAlign=ContentAlignment.TopRight;summary.Controls.Add(grand,1,0);page.Controls.Add(summary);page.Controls.Add(bar);page.Controls.Add(Header("Abos & Verträge",items.Count+" erkannt · "+UiFormat.Money(items.Sum(s=>s.Monthly),snapshot.Currency)+" / Monat"));
    }
    void SubscriptionDetails(Subscription item){using var details=new Form{Text=item.Name,ClientSize=new Size(550,410),StartPosition=FormStartPosition.CenterParent,Font=Font};var table=Table(["Datum","Betrag","Verwendungszweck"]);foreach(var e in item.Entries.OrderByDescending(e=>e.Date))table.Rows.Add(e.Date.ToString("dd.MM.yyyy"),UiFormat.Money(e.Amount,e.Currency),e.Purpose);details.Controls.Add(table);AddHistory(details,item);if(item.CancellationUrl!=null){var b=ActionButton("Kündigung / Konto verwalten",()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.CancellationUrl){UseShellExecute=true}));b.Dock=DockStyle.Bottom;details.Controls.Add(b);}details.ShowDialog(this);}
    void Calendar(IEnumerable<Entry> input){
        var entries=input.ToArray();var container=new Panel{Dock=DockStyle.Fill};page.Controls.Add(container);
        var nav=new FlowLayoutPanel{Dock=DockStyle.Top,Height=42};nav.Controls.Add(ActionButton("‹",()=>{month=month.AddMonths(-1);ShowTab(active);}));nav.Controls.Add(Label(month.ToString("MMMM yyyy",CultureInfo.GetCultureInfo("de-DE")),18,true));nav.Controls.Add(ActionButton("›",()=>{month=month.AddMonths(1);ShowTab(active);}));
        int weeks=(((int)month.DayOfWeek+6)%7+DateTime.DaysInMonth(month.Year,month.Month)+6)/7;float scale=DeviceDpi/96f;
        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true};var grid=new TableLayoutPanel{Dock=DockStyle.Top,Height=(int)((24+weeks*54)*scale),ColumnCount=7,RowCount=weeks+1};bool weekends=BankCalendar.WeekendBookings(snapshot.Entries);for(int i=0;i<7;i++)grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,!weekends&&i>=5?55:100));grid.RowStyles.Add(new RowStyle(SizeType.Absolute,24*scale));for(int i=0;i<weeks;i++)grid.RowStyles.Add(new RowStyle(SizeType.Absolute,54*scale));scroll.Controls.Add(grid);
        string[] days=["Mo","Di","Mi","Do","Fr","Sa","So"];for(int i=0;i<7;i++)grid.Controls.Add(Label(days[i],13,true),i,0);
        var daysWithExpenses=entries.Where(e=>e.Date.Year==month.Year&&e.Date.Month==month.Month&&e.Amount<0).ToLookup(e=>e.Date.Day);
        var sums=daysWithExpenses.ToDictionary(g=>g.Key,g=>-g.Sum(e=>e.Amount));decimal max=sums.Count>0?sums.Values.Max():0;int offset=((int)month.DayOfWeek+6)%7;
        for(int day=1;day<=DateTime.DaysInMonth(month.Year,month.Month);day++){int d=day;decimal amount=sums.GetValueOrDefault(day);float t=max>0?(float)(amount/max):0;var b=new CalendarDay(day,daysWithExpenses[day].ToArray(),snapshot.Currency,()=>ShowDay(entries,new DateOnly(month.Year,month.Month,d)));b.Dock=DockStyle.Fill;b.BackColor=Color.FromArgb(255,(int)(249-100*t),(int)(246-105*t));int cell=offset+day-1;grid.Controls.Add(b,cell%7,cell/7+1);}
        container.Controls.Add(scroll);container.Controls.Add(nav);
    }
    void ShowDay(Entry[] entries,DateOnly date){using var form=new Form{Text=date.ToString("dd.MM.yyyy"),ClientSize=new Size(600,380),StartPosition=FormStartPosition.CenterParent,Font=Font};var table=Table(["Händler","Betrag","Zweck"]);foreach(var e in entries.Where(e=>e.Date==date))table.Rows.Add(e.Merchant,UiFormat.Money(e.Amount,e.Currency),e.Purpose);form.Controls.Add(table);form.ShowDialog(this);}
    void Age(Entry[] entries){
        var stack=Stack();var select=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=160};select.Items.AddRange(["letzte 10","letzte 25","letzte 50"]);select.SelectedIndex=0;stack.Controls.Add(Label("Money Age",20,true));stack.Controls.Add(Label("Wie alt ist das Geld, das du ausgibst?"));stack.Controls.Add(select);
        var result=Label("",32,true);var coverage=Label("",14);var explanation=Label("Das älteste Geld wird zuerst ausgegeben (FIFO).\nLücken in der Historie oder Dispo können Ausgaben teilweise ungedeckt lassen.");stack.Controls.Add(result);stack.Controls.Add(coverage);stack.Controls.Add(explanation);
        void Update(){var age=MoneyAgeResult.Calculate(entries,new[]{10,25,50}[select.SelectedIndex]);result.Text=age.Days is {} d?d.ToString("N1")+" Tage · "+age.Band:"Noch keine gedeckten Ausgaben";coverage.Text=$"{age.Samples} Ausgaben im Fenster · {age.Total} insgesamt\n{age.Uncovered} teilweise oder vollständig ungedeckt"+(age.Previous is {} p?$"\nVorheriges Fenster: {p:N1} Tage · Veränderung: {age.Days-p:+0.0;-0.0;0} Tage":"")+(age.Minimum is {} min?$"\nSpanne: {min:N1} bis {age.Maximum:N1} Tage":"");}select.SelectedIndexChanged+=(_,_)=>Update();Update();
    }
    void ShowAssignments(){
        using var dialog=new Form{Text="Eigene Regeln · Zuordnungen",ClientSize=new Size(660,430),Font=Font,StartPosition=FormStartPosition.CenterParent};
        var table=Table(["Konto","Händler","Zuordnung"]);
        void Reload(){table.Rows.Clear();foreach(var pair in owner.AnalysisAssignments){var account=snapshot.Accounts.FirstOrDefault(a=>pair.Key.StartsWith(a.Id+"/",StringComparison.Ordinal));if(account==null)continue;var merchant=pair.Key[(account.Id.Length+1)..];int i=table.Rows.Add(account.Name,merchant,pair.Value);table.Rows[i].Tag=pair.Key;}}
        var reset=ActionButton("Zurücksetzen",()=>{if(table.CurrentRow?.Tag is string key){owner.ResetRecurringAssignment(key);Reload();}});reset.Dock=DockStyle.Bottom;dialog.Controls.Add(table);dialog.Controls.Add(reset);Reload();dialog.ShowDialog(this);
    }
    void Rules(){
        var list=Table(["Aktiv","Regel","Priorität"]);foreach(var rule in owner.AnalysisRules){int i=list.Rows.Add(rule.Enabled?"Ja":"Nein",AssignmentRules.Summary(rule),rule.Priority);list.Rows[i].Tag=rule;}
        void Edit(AssignmentRule? rule){using var editor=new RuleAssistant(owner,snapshot,rule);if(editor.ShowDialog(this)==DialogResult.OK)ShowTab(4);}
        list.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0)Edit((AssignmentRule)list.Rows[e.RowIndex].Tag!);};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};actions.Controls.Add(ActionButton("Regel-Assistent",()=>Edit(null)));actions.Controls.Add(ActionButton("Eigene Zuordnungen",ShowAssignments));actions.Controls.Add(ActionButton("Händler-Regeln",owner.OpenMerchantRules));actions.Controls.Add(ActionButton("Gemerkte Händler",()=>owner.ShowLearnedMerchants(false)));actions.Controls.Add(ActionButton("Bearbeiten",()=>{if(list.CurrentRow?.Tag is AssignmentRule r)Edit(r);}));actions.Controls.Add(ActionButton("Aktivieren / Deaktivieren",()=>{if(list.CurrentRow?.Tag is AssignmentRule r){owner.SaveAnalysisRule(r with{Enabled=!r.Enabled});ShowTab(4);}}));actions.Controls.Add(ActionButton("Löschen",()=>{if(list.CurrentRow?.Tag is AssignmentRule r){owner.DeleteAnalysisRule(r.Id);ShowTab(4);}}));
        if(TopLevel)actions.Controls.Add(ActionButton("Fertig",Close));
        page.Controls.Add(list);page.Controls.Add(actions);page.Controls.Add(Header("Regeln & Zuordnungen","Eigene Bedingungen und Kategorien · erste passende Regel nach Priorität"));
    }
    internal static DataGridView Table(string[] columns){var grid=new DataGridView{Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=Color.FromArgb(248,250,249),BorderStyle=BorderStyle.None,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,GridColor=Color.FromArgb(232,234,233),AutoGenerateColumns=false,EnableHeadersVisualStyles=false};grid.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(240,243,241);grid.RowTemplate.Height=38;grid.DefaultCellStyle.BackColor=grid.BackgroundColor;grid.DataBindingComplete+=(_,_)=>grid.ClearSelection();foreach(var name in columns)grid.Columns.Add(name,name);return grid;}
}
