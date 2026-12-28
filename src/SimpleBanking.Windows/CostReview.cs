namespace SimpleBanking;

internal sealed partial class DashboardWindow
{
    void AddCostReview(FlowLayoutPanel list,IReadOnlyList<Subscription> subscriptions)
    {
        var today=DateOnly.FromDateTime(DateTime.Today);
        var since=today.AddYears(-1);
        var rows=snapshot.Entries.Where(e=>!e.Pending&&e.Date>since&&e.Date<=today).ToArray();
        var findings=new List<(string Title,decimal Cost)>();
        foreach(var contract in subscriptions)
        {
            var history=contract.Entries.OrderBy(e=>e.Date).ToArray();
            if(history.Length<4||history[^1].Date<since||history[^1].Amount!=history[^2].Amount)continue;
            var earlier=history.LastOrDefault(e=>e.Date<=since)??history[0];
            var difference=BankCalendar.Monthly(earlier.Amount-history[^1].Amount,contract.Cadence);
            if(difference>=.50m)findings.Add((contract.Name+" · Mehrkosten pro Jahr",difference*12));
        }
        foreach(var account in snapshot.Accounts)
        {
            var accountRows=rows.Where(e=>e.AccountId==account.Id).ToArray();
            decimal fees=-accountRows.Where(e=>e.Amount<0&&(RecurringCosts.BankFee(e,account.BankName??account.Name)||
                e.Purpose.Contains("Sollzins",StringComparison.OrdinalIgnoreCase))).Sum(e=>e.Amount);
            if(fees>0)findings.Add((account.Name+" · Gebühren und Zinsen",fees));
            foreach(var group in accountRows.Where(e=>e.Amount<=-10).GroupBy(e=>(e.Date,e.Merchant,e.Amount,e.Purpose)).Where(g=>g.Count()>1))
                findings.Add(($"{group.Key.Date:dd.MM.} · {group.Key.Merchant} · möglicherweise doppelt",-group.Key.Amount*(group.Count()-1)));
        }
        var button=ActionButton("Wo zahle ich zu viel?   "+UiFormat.Money(findings.Sum(f=>f.Cost),snapshot.Currency),()=>{
            using var form=new Form{Text="Wo zahle ich zu viel?",ClientSize=new Size(650,430),Font=Font,StartPosition=FormStartPosition.CenterParent};
            var table=Table(["Letzte zwölf Monate","Betrag"]);
            table.Columns[0].FillWeight=260;
            foreach(var finding in findings)table.Rows.Add(finding.Title,UiFormat.Money(finding.Cost,snapshot.Currency));
            foreach(var account in snapshot.Accounts.Where(a=>a.BalanceKnown))
            {
                var history=rows.Where(e=>e.AccountId==account.Id).ToArray();
                var changes=history.GroupBy(e=>e.Date).ToDictionary(g=>g.Key,g=>g.Sum(e=>e.Amount));
                int minus=0;
                decimal balance=account.Balance;
                var first=history.Select(e=>e.Date).DefaultIfEmpty(today).Min();
                for(var day=today;day>first;day=day.AddDays(-1))
                {
                    balance-=changes.GetValueOrDefault(day);
                    if(balance<0)minus++;
                }
                table.Rows.Add(account.Name+" · Tage im Minus",minus);
            }
            foreach(var group in subscriptions.Where(s=>s.Category!="other").GroupBy(s=>s.Category).Where(g=>g.Count()>1))
                table.Rows.Add("Ähnliche Verträge · "+string.Join(", ",group.Select(s=>s.Name)),"Prüfen");
            table.Rows.Add("Auffällige Beträge insgesamt",UiFormat.Money(findings.Sum(f=>f.Cost),snapshot.Currency));
            form.Controls.Add(table);form.ShowDialog(this);
        });
        list.Controls.Add(button);
    }

    void AddHistory(Form details,Subscription item)
    {
        var history=item.Entries.OrderBy(e=>e.Date).ToArray();
        if(history.Length==0)return;
        var today=DateOnly.FromDateTime(DateTime.Today);
        var before=history.LastOrDefault(e=>e.Date<=today.AddYears(-1));
        string text=$"Seit {history[0].Date:dd.MM.yyyy}  ·  {UiFormat.Money(item.Monthly*12,snapshot.Currency)} im Jahr";
        if(before!=null)text+="  ·  vor einem Jahr "+UiFormat.Money(-before.Amount,snapshot.Currency);
        if(history.Length>=3&&item.Cadence!=PaymentFrequency.Irregular)
        {
            var p=new RecurringPayment(item.Name,item.Id,item.LastAmount,0,0,item.Cadence,item.LastDate,item.Category,1,[]);
            var due=BankCalendar.OpenDay(RecurringCosts.NextExpected(p));
            if(due<today&&history.TakeLast(3).Max(e=>e.Date.Day)-history.TakeLast(3).Min(e=>e.Date.Day)<=5)
                text+=$"\nÜberfällig seit {due:dd.MM.yyyy}";
        }
        if(item.LastAmount>-(before??history[0]).Amount)text+="\nPreis gestiegen · Kündigungsfrist in der Änderungsmitteilung prüfen.";
        var header=Label(text,13,true);header.Dock=DockStyle.Top;header.Padding=new Padding(10);details.Controls.Add(header);
    }
}
