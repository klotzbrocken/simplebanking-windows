namespace SimpleBanking;

internal sealed record AttentionItem(string Key,int Priority,string Title,string Body,string Detail,Entry? Entry);
internal static class AttentionInbox
{
    internal static bool Sensitive(Entry e)
    {
        string text=string.Join(' ',e.Merchant,e.Category,e.Purpose,e.AdditionalInformation).ToLowerInvariant();
        return new[]{"gesundheit","apothek","arzt","praxis","klinik","kranken","therapie","partei","gewerkschaft","kirch","moschee","synagoge","religion","ver.di","ig metall"}.Any(text.Contains);
    }

    internal static List<AttentionItem> Analyze(IEnumerable<Entry> input,DateOnly today,AccountFinanceSettings settings)
    {
        var all=input.Where(e=>!e.Pending&&e.Date<=today).OrderByDescending(e=>e.Date).ToArray();
        var history=all.Where(e=>e.Date>=today.AddYears(-1)).ToArray();
        var expenses=history.Where(e=>e.Amount<0).ToArray();
        var recent=expenses.Where(e=>e.Date>=today.AddDays(-14)).ToArray();
        var result=new List<AttentionItem>();
        string Name(Entry e)=>RecurringCosts.Merchant(e);
        string Money(Entry e)=>UiFormat.Money(Math.Abs(e.Amount),e.Currency);
        foreach(var group in recent.Where(e=>e.Amount<=-10).GroupBy(e=>(e.Date,Merchant:Name(e),e.Amount,e.Purpose)).Where(g=>g.Count()>1))
        {
            var e=group.First();
            result.Add(new("duplicate:"+e.Id,1,"Möglicherweise doppelt · "+Name(e),"Gleicher Tag, Betrag und Buchungstext.",Money(e)+" × "+group.Count(),e));
        }
        foreach(var group in history.Where(e=>e.Amount>0&&Mmi.Kind(e)!="transfer").GroupBy(Name))
        {
            var last=group.Take(3).ToArray();
            if(last.Length<3||last[0].Date<today.AddDays(-62)||last.Take(2).Zip(last.Skip(1),(a,b)=>a.Date.DayNumber-b.Date.DayNumber).Any(n=>n is <25 or >35))continue;
            bool salary=last.All(RecurringCosts.SalaryCredit);
            if(!salary&&(last.Max(e=>e.Amount)>1.2m*last.Min(e=>e.Amount)||last.Max(e=>e.Date.Day)-last.Min(e=>e.Date.Day)>6))continue;
            var expected=BankCalendar.OpenDay(BankCalendar.InMonth(last[0].Date.AddMonths(1),last.Max(e=>e.Date.Day)),-1);
            var grace=expected;
            for(int i=0;i<3;i++)grace=BankCalendar.OpenDay(grace.AddDays(1));
            if(today>grace)result.Add(new("income:"+last[0].Id,1,salary?"Gehaltseingang noch nicht erkannt":"Regelmäßiger Eingang fehlt",
                group.Key+" · erwartet am "+expected.ToString("dd.MM."),Money(last[0]),last[0]));
        }
        var credits=all.Where(e=>e.Amount>0).ToLookup(Name);
        foreach(var row in all.Where(e=>e.RefundExpected<=today.AddDays(-14)))
            if(!credits[Name(row)].Any(c=>c.Date>=row.RefundExpected&&c.Currency==row.Currency))
                result.Add(new("refund:"+row.Id,1,"Erstattung ausstehend · "+Name(row),"Seit mindestens 14 Tagen erwartet.",Money(row),row));
        foreach(var row in history.Where(e=>e.Date>=today.AddDays(-28)&&
            new[]{"RÜCKLASTSCHRIFT","RÜCKGABE LASTSCHRIFT","NICHT EINGELÖST","RUECKLASTSCHRIFT"}.Any((e.Purpose+" "+e.AdditionalInformation).ToUpperInvariant().Contains)))
            if(!recent.Any(e=>e.Date>row.Date&&Name(e)==Name(row)&&e.Amount==-Math.Abs(row.Amount)))
                result.Add(new("returned:"+row.Id,1,"Zahlung zurückgegangen · "+Name(row),"Bitte prüfen, ob der Betrag noch offen ist.",Money(row),row));
        foreach(var series in Subscriptions.Detect(history).Where(s=>s.Cadence!=PaymentFrequency.Irregular&&s.Entries.Count>=4))
        {
            var rows=series.Entries.OrderBy(e=>e.Date).ToArray();
            var latest=rows[^1];
            if(latest.Amount!=rows[^2].Amount||latest.Date<today.AddDays(-14)||rows[^3].Amount!=rows[^4].Amount||
                BankCalendar.Monthly(rows[^3].Amount-latest.Amount,series.Cadence)<.50m)continue;
            result.Add(new("sub-increase:"+rows[^2].Id,2,series.Name+" ist teurer geworden","Zwei Abrechnungen zum neuen Preis.",Money(rows[^3])+" → "+Money(latest),latest));
        }
        var known=all.Where(e=>e.Date<today.AddDays(-14)&&DirectDebitWatch.IsDebit(e)).Select(DirectDebitWatch.Creditor).ToHashSet();
        foreach(var row in recent.Where(DirectDebitWatch.IsDebit).DistinctBy(DirectDebitWatch.Creditor))
            if(DirectDebitWatch.Creditor(row) is {} creditor&&!known.Contains(creditor))
                result.Add(new("new-debit:"+creditor,2,"Neue Lastschrift · "+Name(row),Money(row),
                    DirectDebitWatch.Returnable(row)?"Rückgabe bis "+row.Date.AddDays(56).ToString("dd.MM.yyyy"):"",row));
        var month=new DateOnly(today.Year,today.Month,1);
        foreach(var category in expenses.GroupBy(e=>e.Category))
        {
            var past=category.Where(e=>e.Date<month).GroupBy(e=>(e.Date.Year,e.Date.Month)).Select(g=>-g.Sum(e=>e.Amount)).ToArray();
            if(past.Length<2)continue;
            decimal median=CashForecast.Median(past),current=-category.Where(e=>e.Date>=month).Sum(e=>e.Amount);
            if(median>0&&current>=1.3m*median&&current-median>=50)
                result.Add(new("category:"+category.Key+month,3,category.Key+" diesen Monat deutlich höher",$"Das {current/median:N1}-Fache des Üblichen.",UiFormat.Money(median,category.First().Currency)+" im mittleren Monat",category.First()));
        }
        result.AddRange(all.Where(e=>e.ReminderAt is {} at&&DateOnly.FromDateTime(at)<=today&&!e.ReminderDone)
            .Select(e=>new AttentionItem("reminder:"+e.Id,3,"Erinnerung · "+e.Merchant,e.Note.Length>0?e.Note:e.Purpose,e.ReminderAt!.Value.ToString("g"),e)));
        return result.OrderBy(c=>c.Priority).DistinctBy(c=>c.Key).ToList();
    }
}

internal sealed partial class MainWindow
{
    internal event Action? ImportantNotice;
    readonly Dictionary<string,List<AttentionItem>> alertsByAccount=[];
    IEnumerable<AttentionItem> Alerts()
    {
        var today=DateOnly.FromDateTime(DateTime.Today);
        foreach(var a in data.Accounts.Where(a=>unifiedAccounts||a.Id==SelectedAccount?.Id))
        {
            if(!alertsByAccount.TryGetValue(a.Id,out var alerts))
                alertsByAccount[a.Id]=alerts=AttentionInbox.Analyze(data.Entries.Where(e=>e.AccountId==a.Id),today,Preferences.FinanceFor(a.Id));
            var forecast=recurringCache.GetValueOrDefault(a.Id)?.Forecast;
            var current=alerts.AsEnumerable();
            if(forecast?.Verdict()=="Reicht wohl nicht")
                current=current.Append(new("short:"+forecast.End,1,"Geld bis zum Gehalt knapp",a.Name,"Prognose bis "+forecast.End.ToString("dd.MM."),null));
            foreach(var item in current)
            {
                var key=a.Id+"/"+item.Key;
                if(data.AttentionReadUntil.GetValueOrDefault(key)>=today||!Preferences.SensitiveAlerts&&item.Entry is {} row&&AttentionInbox.Sensitive(row))continue;
                yield return item with{Key=key};
            }
        }
    }
    internal int AttentionCount()=>IsLocked?0:Alerts().Take(5).Count();
    void NotifyImportant()
    {
        if(demo||!Unlocked||!Preferences.ImportantAlerts)return;
        var today=DateOnly.FromDateTime(DateTime.Today);
        var keys=Alerts().Where(c=>c.Priority==1&&(c.Entry==null||!AttentionInbox.Sensitive(c.Entry))).Select(c=>c.Key).ToHashSet();
        bool notify=data.LastImportantNotice!=today&&keys.Except(data.NotifiedKeys).Any();
        if(!notify)return;
        data.LastImportantNotice=today;data.NotifiedKeys=keys;Save();ImportantNotice?.Invoke();
    }
    internal void OpenAttentionInbox()
    {
        if(!RequireUnlocked())return;
        var today=DateOnly.FromDateTime(DateTime.Today);
        var cards=Alerts().OrderBy(c=>c.Priority).Take(5).ToArray();
        using var dialog=new Form{Text="Was muss ich tun?",ClientSize=new Size(460,550),StartPosition=FormStartPosition.CenterParent,BackColor=BackColor,Font=Font};
        var list=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(16,14,16,14)};
        dialog.Controls.Add(list);
        list.Controls.Add(DashboardWindow.ActionButton("Händler einordnen",()=>ShowLearnedMerchants(true)));
        if(cards.Length==0)list.Controls.Add(DashboardWindow.Label("Heute nichts Auffälliges",20,true));
        foreach(var item in cards)
        {
            var card=new RoundedCard{Width=400,MinimumSize=new Size(400,0)};
            card.Controls.Add(DashboardWindow.Label(item.Title,14,true));
            card.Controls.Add(DashboardWindow.Label(item.Body,12));
            if(item.Detail.Length>0)card.Controls.Add(DashboardWindow.Label(item.Detail,11));
            foreach(var label in card.Controls.OfType<Label>())label.MaximumSize=new Size(350,0);
            void Mute(DateOnly until){data.AttentionReadUntil[item.Key]=until;Save();card.Hide();RefreshEntries();}
            var actions=new FlowLayoutPanel{Width=360,AutoSize=true};
            actions.Controls.Add(DashboardWindow.ActionButton("Ansehen",()=>{dialog.Close();if(item.Entry is {} entry)OpenEntryDetail(entry);else OpenForecast();}));
            actions.Controls.Add(DashboardWindow.ActionButton("Eine Woche",()=>Mute(today.AddDays(6))));
            actions.Controls.Add(DashboardWindow.ActionButton("Für immer",()=>Mute(DateOnly.MaxValue)));
            card.Controls.Add(actions);list.Controls.Add(card);
        }
        dialog.ShowDialog(this);
    }
}
