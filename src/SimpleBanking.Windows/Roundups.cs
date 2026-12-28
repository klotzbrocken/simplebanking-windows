namespace SimpleBanking;
public sealed record RoundupResolution(string Id,string AccountId,List<DateOnly> Dates,decimal Amount,string State,string SavingsIban,string Recipient,DateOnly? SentOn=null,bool Payday=false);
internal static class RoundupMath
{
    internal static int Cents(decimal amount,int step){if(amount>=0||step<=0)return 0;decimal cents=decimal.Round(-amount*100,0,MidpointRounding.AwayFromZero);decimal remainder=cents%step;return remainder==0?0:(int)(step-remainder);}
    internal static Dictionary<DateOnly,decimal> Days(IEnumerable<Entry> entries,int step,string savingsIban,ISet<DateOnly> excluded)=>entries.Where(e=>!e.Pending&&e.Date<=DateOnly.FromDateTime(DateTime.Today)&&e.Currency=="EUR"&&e.Amount<0&&!excluded.Contains(e.Date)&&(savingsIban.Length==0||BankingRules.NormalizeIban(e.CounterpartyIban)!=savingsIban)).GroupBy(e=>e.Date).ToDictionary(g=>g.Key,g=>g.Sum(e=>Cents(e.Amount,step))/100m);
}
internal sealed partial class MainWindow
{
    void UpdateRoundupPayment(TransferDraft draft,string state){if(draft.RoundupId is not {} id)return;int index=data.Roundups.FindIndex(p=>p.Id==id);if(index>=0)data.Roundups[index]=data.Roundups[index] with{State=state};}
    void ReleaseRoundup(TransferDraft draft){if(draft.RoundupId is {} id)data.Roundups.RemoveAll(p=>p.Id==id&&p.State=="Vorbereitet");Save();}
    bool exactBalance;
    internal bool RoundDisplay=>Preferences.RoundBalances&&!exactBalance&&(Control.ModifierKeys&Keys.Alt)==0;
    internal void ToggleExactBalance()
    {
        exactBalance=!exactBalance;
        RefreshEntries();
    }
    internal int RoundingStep=>Preferences.RoundStep is 1 or 2 or 5 or 10?Preferences.RoundStep:5;
    internal decimal PendingSavings(Account account)
    {
        var sent=data.Roundups.Where(r=>r.AccountId==account.Id&&r.SentOn!=null&&r.State is "Übertragen" or "Ausgang unklar" or "Übermittlung begonnen" or "Auszahlung simuliert").ToArray();
        if(sent.Length==0)return 0;
        var booked=data.Entries.Where(e=>e.AccountId==account.Id&&e.Amount<0&&(!e.Pending||!account.BalanceIsBooked)).ToList();
        decimal total=0;
        foreach(var item in sent.OrderBy(r=>r.SentOn))
        {
            int index=booked.FindIndex(e=>e.Amount==-item.Amount&&e.Date>=item.SentOn&&BankingRules.NormalizeIban(e.CounterpartyIban)==item.SavingsIban);
            if(index>=0)booked.RemoveAt(index);else total+=item.Amount;
        }
        return total;
    }
    internal decimal DisplayAmount(Account account)
    {
        decimal value=account.Balance-PendingSavings(account);
        return RoundDisplay?decimal.Floor(value/RoundingStep)*RoundingStep:value;
    }
    internal void OpenRoundups()
    {
        if(!RequireUnlocked()||SelectedAccount is not {} account||account.Currency!="EUR"||bankBusy)return;
        using var window=new Form{Text="Aufrunden",ClientSize=new Size(460,490),StartPosition=FormStartPosition.CenterParent,Font=Font};
        var body=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(20),FlowDirection=FlowDirection.TopDown,WrapContents=false};
        window.Controls.Add(body);
        var enabled=new CheckBox{Text="Kontostand abrunden",Checked=Preferences.RoundBalances,AutoSize=true};
        body.Controls.Add(enabled);
        var step=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=200,AccessibleName="Abrunden auf"};
        int[] steps=[1,2,5,10];
        step.Items.AddRange(steps.Select(v=>"Auf "+v+" €").ToArray());step.SelectedIndex=Array.IndexOf(steps,RoundingStep);
        body.Controls.Add(step);
        var today=DateOnly.FromDateTime(DateTime.Today);
        var last=data.Roundups.LastOrDefault(r=>r.AccountId==account.Id);
        var saved=data.Roundups.Where(r=>r.AccountId==account.Id&&r.State is "Übertragen" or "Auszahlung simuliert").Sum(r=>r.Amount);
        body.Controls.Add(DashboardWindow.Label("Bisher gespart   "+UiFormat.Money(saved,"EUR"),15,true));
        body.Controls.Add(DashboardWindow.Label("Alt gedrückt halten für exakte Beträge."));
        var name=new TextBox{Width=390,PlaceholderText="Kontoinhaber des Sparkontos",Text=last?.Recipient??(demo?"Tagesgeld · Demo":"")};
        var iban=new TextBox{Width=390,PlaceholderText="Sparkonto-IBAN",Text=last?.SavingsIban??(demo?data.Accounts.Last().Iban:"")};
        body.Controls.Add(name);body.Controls.Add(iban);
        var salary=data.Entries.Where(e=>e.AccountId==account.Id&&!e.Pending&&e.Date<=today&&e.Date>=today.AddDays(-2)&&e.Amount>0&&RecurringCosts.SalaryCredit(e)).MaxBy(e=>e.Date);
        var plan=CalculateRecurring(data.Entries,account,today).Forecast;
        var transfer=DashboardWindow.ActionButton("",()=>Offer(false));
        var payday=DashboardWindow.ActionButton("",()=>Offer(true));
        body.Controls.Add(transfer);body.Controls.Add(payday);
        var reason=DashboardWindow.Label("");reason.MaximumSize=new Size(390,0);body.Controls.Add(reason);
        decimal Amount(int multiple)=>decimal.Round((account.Balance-PendingSavings(account))%multiple,2);
        bool Allowed(decimal amount)=>enabled.Checked&&amount>=1&&account.BalanceKnown&&account.Balance>=amount&&plan?.Verdict(amount+PendingSavings(account))=="Reicht"&&!unifiedAccounts;
        void Update()
        {
            Preferences.RoundBalances=enabled.Checked;Preferences.RoundStep=steps[step.SelectedIndex];
            Preferences.Save();exactBalance=false;RefreshEntries();
            var value=Amount(RoundingStep);
            transfer.Text="Übertrag aufs Sparkonto  ·  "+UiFormat.Money(Math.Max(0,value),"EUR");
            transfer.Enabled=Allowed(value);
            payday.Visible=salary!=null&&!data.Roundups.Any(r=>r.AccountId==account.Id&&r.Payday&&r.Dates.Contains(salary.Date)&&r.State!="Fehlgeschlagen");
            payday.Text="Auf "+UiFormat.Money(account.Balance-PendingSavings(account)-Amount(50),"EUR")+" glätten  ·  "+UiFormat.Money(Math.Max(0,Amount(50)),"EUR");
            payday.Enabled=Allowed(Amount(50));
            reason.Text=unifiedAccounts?"Bitte ein einzelnes Konto wählen.":!enabled.Checked?"Aufrunden ist ausgeschaltet.":transfer.Enabled?"":plan?.Reason??"Ab 1 € möglich, wenn das Geld bis zum Gehalt reicht.";
        }
        void Offer(bool smooth)
        {
            decimal amount=Amount(smooth?50:RoundingStep);
            if(!Allowed(amount)||bankBusy||!Unlocked)return;
            var pot=new RoundupResolution(Guid.NewGuid().ToString("N"),account.Id,[smooth?salary!.Date:today],amount,"Vorbereitet",BankingRules.NormalizeIban(iban.Text),name.Text.Trim(),today,smooth);
            var draft=new TransferDraft(account.Id,pot.Recipient,pot.SavingsIban,amount,"simplebanking · Aufrunden",RoundupId:pot.Id);
            if(BankingRules.Validate(draft) is {} error){MessageBox.Show(window,error);return;}
            if(pot.SavingsIban==account.Iban){MessageBox.Show(window,"Bitte ein anderes Sparkonto wählen.");return;}
            data.Roundups.Add(pot);
            try{Save();}catch{data.Roundups.Remove(pot);throw;}
            window.Close();EditTransfer(draft);
        }
        enabled.CheckedChanged+=(_,_)=>Update();step.SelectedIndexChanged+=(_,_)=>Update();
        Update();window.ShowDialog(this);
    }
}
