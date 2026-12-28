using System.Drawing.Drawing2D;

namespace SimpleBanking;

internal sealed partial class MainWindow
{
    internal int? LearnedPayday(AccountFinanceSettings settings)
    {
        var account=data.Accounts.FirstOrDefault(a=>ReferenceEquals(settings,Preferences.FinanceFor(a.Id)));
        if(account==null)return null;
        return BankCalendar.SalaryCycle(data.Entries.Where(e=>e.AccountId==account.Id),settings,DateOnly.FromDateTime(DateTime.Today)).Learned;
    }
    internal void OpenForecast()
    {
        if(sidebarOpen&&!IsLocked) ShowSidebarDashboard(7);
        else OpenDashboard(7);
    }

    internal string AfterTransfer(Account account,decimal amount)
    {
        if(!account.BalanceKnown)return "Kontostand unbekannt";
        var settings=Preferences.FinanceFor(account.Id);
        var plan=recurringCache.GetValueOrDefault(account.Id)?.Forecast;
        decimal after=(plan?.Start??account.Balance)-amount;
        string Money(decimal value)=>UiFormat.Money(value,account.Currency);
        var warning=after < -settings.DispoLimit ? Money(-settings.DispoLimit-after)+" über dem Limit" :
            after<0?"im Dispo":after<settings.Buffer?"unter dem Puffer":"";
        if(plan?.Verdict(amount) is {} verdict && verdict!=plan.Verdict())
            warning+=(warning.Length>0?" · ":"")+verdict+" bis "+plan.End.ToString("dd.MM.");
        return "Danach "+Money(after)+(warning.Length>0?" · "+warning:"");
    }
}

internal sealed partial class DashboardWindow
{
    void FinancialStatus()
    {
        var today=DateOnly.FromDateTime(DateTime.Today);
        var month=new DateOnly(today.Year,today.Month,1);
        var stack=Stack();
        void Line(string text,int size=14,bool bold=false)
        {
            var label=Label(text,size,bold);
            void Fit()=>label.MaximumSize=new Size(Math.Max(260,stack.ClientSize.Width-32),0);
            Fit();
            stack.ClientSizeChanged+=(_,_)=>Fit();
            stack.Controls.Add(label);
        }
        Line(snapshot.Name,14,true);
        var rows=snapshot.Entries.Where(e=>!e.Pending&&e.Date<=today).ToArray();
        if(snapshot.Accounts.Length==0||rows.Length==0){Line("Noch keine Umsätze für den Finanzstatus.");return;}
        var grouped=rows.ToLookup(e=>e.AccountId);
        var start=snapshot.Accounts.Max(a=>a.HistoryFrom??grouped[a.Id].Select(e=>(DateOnly?)e.Date).Min()??today);
        var first=month.AddMonths(-12);
        while(first<start)first=first.AddMonths(1);
        int months=(month.Year-first.Year)*12+month.Month-first.Month;
        if(months<=0){Line("Für den Finanzstatus wird ein voller Monat benötigt.");return;}
        var summaries=snapshot.Accounts.Select(a=>owner.CalculateRecurring(snapshot.Entries,a,today)).ToArray();
        var flows=owner.MonthClassification();
        var full=rows.Where(e=>e.Date>=first&&e.Date<month&&flows.Includes(e)).ToArray();
        decimal income=full.Where(e=>e.Amount>0).Sum(e=>e.Amount)/months;
        decimal expenses=-full.Where(e=>e.Amount<0).Sum(e=>e.Amount)/months;
        decimal fixedCosts=summaries.SelectMany(s=>s.Payments).Where(p=>p.Category!="savings"&&p.Confidence>=.6)
            .Sum(p=>BankCalendar.Monthly(p.AverageAmount,p.Frequency));
        var changes=rows.GroupBy(e=>(e.AccountId,e.Date)).ToDictionary(g=>g.Key,g=>g.Sum(e=>e.Amount));
        var balances=snapshot.Accounts.ToDictionary(a=>a.Id,a=>a.Balance-(a.BalanceIsBooked?0:snapshot.Entries.Where(e=>e.Pending&&e.AccountId==a.Id&&e.Amount<0&&!BankCalendar.FutureTransfer(e,today)).Sum(e=>e.Amount)));
        bool known=snapshot.Accounts.All(a=>a.BalanceKnown);
        var lows=new Dictionary<DateOnly,decimal>();
        int negative=0,latest=0,days=Math.Min(365,today.DayNumber-start.DayNumber);
        for(int i=1;i<=days&&known;i++)
        {
            var date=today.AddDays(-i);
            foreach(var a in snapshot.Accounts) balances[a.Id]-=changes.GetValueOrDefault((a.Id,date.AddDays(1)));
            if(balances.Values.Any(v=>v<0)){negative++;if(latest==0)latest=i;}
            var key=new DateOnly(date.Year,date.Month,1);
            if(key<month&&key>=month.AddMonths(-6)&&key>=first)
                lows[key]=Math.Min(lows.GetValueOrDefault(key,decimal.MaxValue),balances.Values.Sum());
        }
        decimal? reserve=lows.Count>=3?CashForecast.Median(lows.Values):null;
        decimal left=income-expenses;
        int[] scores=[
            left>=0?(income>0&&10*left>=income?2:1):(20*-left<=income||12*-left<=(reserve??0)?1:0),
            reserve==null?1:reserve<0?0:reserve>=expenses?2:1,
            !known?1:negative==0&&snapshot.Accounts.All(a=>a.Balance>=0)?2:negative*10>days&&latest<=90?0:1,
            fixedCosts>0&&income>0&&fixedCosts*2<=income?2:1];
        string grade=scores.Sum() switch {>=7=>"Solide",>=5 when !scores.Contains(0)=>"In Ordnung",>=3=>"Angespannt",_=>"Kritisch"};
        string Money(decimal value)=>UiFormat.Money(value,snapshot.Currency);
        Line(grade,28,true);
        Line($"{months} volle Monate"+(months<3||reserve==null?" · erste Einschätzung":""));
        Line("Monatlich übrig   "+Money(left),16,true);
        Line(Money(income)+" Einnahmen abzüglich "+Money(expenses)+" Ausgaben. Ab 10 % Überschuss ist der Spielraum gut.");
        Line("Reserve   "+(reserve.HasValue?Money(reserve.Value):"noch offen"),16,true);
        Line("Der mittlere Monatstiefststand sollte die Ausgaben eines Monats decken.");
        Line("Tage im Minus   "+(known?$"{negative} von {days}":"unbekannt"),16,true);
        Line("Mehr als jeder zehnte Tag im Minus zählt, wenn das letzte Minus höchstens 90 Tage zurückliegt.");
        Line("Fest verplant   "+Money(fixedCosts),16,true);
        Line("Bis zur Hälfte der Einnahmen bleibt genug Spielraum für variable Ausgaben.");
        stack.Controls.Add(ActionButton("Reicht mein Geld?",()=>ShowTab(7)));
    }

    void ForecastPage()
    {
        var stack=Stack();
        if(snapshot.Accounts.Length==0){stack.Controls.Add(Label("Bitte ein Konto auswählen."));return;}
        var selected=snapshot.Accounts.FirstOrDefault(a=>a.Id==forecastAccount)??snapshot.Accounts[0];
        if(snapshot.Accounts.Length>1)
        {
            var accounts=new ComboBox{Width=300,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Prognosekonto"};
            accounts.Items.AddRange(snapshot.Accounts.Select(a=>a.Name).ToArray());
            accounts.SelectedIndex=Array.IndexOf(snapshot.Accounts,selected);
            accounts.SelectedIndexChanged+=(_,_)=>{forecastAccount=snapshot.Accounts[accounts.SelectedIndex].Id;ShowTab(7);};
            stack.Controls.Add(accounts);
        }
        var plan=owner.CalculateRecurring(snapshot.Entries,selected,DateOnly.FromDateTime(DateTime.Today)).Forecast;
        stack.Controls.Add(Label("Reicht mein Geld?  ·  "+selected.Name,18,true));
        if(plan==null||!selected.BalanceKnown){stack.Controls.Add(Label("Kontostand und gebuchte Umsätze erforderlich."));return;}
        string Money(decimal amount)=>UiFormat.Money(amount,selected.Currency);
        void Line(string text,int size=13,bool bold=false)
        {
            var label=Label(text,size,bold);label.MaximumSize=new Size(Math.Max(300,page.ClientSize.Width-70),0);stack.Controls.Add(label);
        }
        Line(plan.Verdict() is {} verdict?$"{verdict}  ·  {Money(plan.Free)} frei bis {plan.End:dd.MM.}":plan.Reason!,20,true);
        if(plan.Reason!=null)return;
        var days=plan.Days.Take(30).ToArray();
        var low=days.MinBy(d=>d.Balance)!;
        var chart=new ForecastChart(days){Height=142,Width=520,AccessibleName="Kontostand der nächsten 30 Tage"};
        var details=Label("",13,true);
        void Fit(){chart.Width=Math.Max(260,stack.ClientSize.Width-36);details.MaximumSize=new Size(chart.Width,0);}
        stack.SizeChanged+=(_,_)=>Fit();
        stack.Controls.Add(chart);stack.Controls.Add(details);Fit();
        void Describe(ForecastDay day)=>details.Text=$"{day.Date:dd.MM.}   {Money(day.Balance)}   "+string.Join(" · ",day.Events.Select(e=>e.Name+" "+Money(e.Amount)));
        chart.Selected+=Describe;Describe(low);
        Line($"Tiefpunkt am {low.Date:dd.MM.}   {Money(low.Balance)}",14,true);
        int count=plan.End.DayNumber-plan.Today.DayNumber;
        Line("Kontostand   "+Money(plan.Start)+"    ·    Feste Ausgaben   "+Money(-plan.Fixed)+"    ·    Feste Einnahmen   "+Money(plan.Income));
        Line($"Alltag für {count} Tage zu {Money(plan.Daily)}   {Money(-count*plan.Daily)}");
        if(plan.Buffer>0)Line("Persönlicher Puffer   "+Money(plan.Buffer));
        Line($"Am {plan.End.AddDays(-1):dd.MM.} voraussichtlich   {Money(plan.Start-plan.Fixed+plan.Income-count*plan.Daily)}",15,true);
        Line("Kann ich mir das leisten?",16,true);
        var cost=new NumericUpDown{Minimum=0,Maximum=10000000,DecimalPlaces=2,ThousandsSeparator=true,Width=165,AccessibleName="Geplante Ausgabe"};
        var answer=Label(plan.Verdict()!,14,true);
        cost.ValueChanged+=(_,_)=>answer.Text=plan.Verdict(cost.Value);
        stack.Controls.Add(cost);stack.Controls.Add(answer);
        if(plan.Exceptions.Length>0)Line("Einmalige Ausgaben außerhalb des Alltags",15,true);
        foreach(var e in plan.Exceptions)Line($"{e.Date:dd.MM.}   {e.Merchant}   {Money(e.Amount)}");
        Line("In den nächsten zwölf Monaten",16,true);
        foreach(var e in plan.Year)Line($"{e.Date:dd.MM.yyyy}   {e.Name}   {Money(e.Amount)}");
    }
    string? forecastAccount;
}

internal sealed class ForecastChart : Control
{
    readonly ForecastDay[] days;
    int index;
    internal event Action<ForecastDay>? Selected;
    internal ForecastChart(ForecastDay[] days)
    {
        this.days=days;
        index=Array.IndexOf(days,days.MinBy(d=>d.Balance));
        DoubleBuffered=true;
        ResizeRedraw=true;
        TabStop=true;
        MouseMove+=(_,e)=>SelectDay((int)Math.Round((e.X-10d)*(days.Length-1)/Math.Max(1,Width-20)));
    }
    void SelectDay(int next)
    {
        index=Math.Clamp(next,0,days.Length-1);
        Selected?.Invoke(days[index]);Invalidate();
    }
    protected override bool IsInputKey(Keys key)=>key is Keys.Left or Keys.Right||base.IsInputKey(key);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(e.KeyCode is Keys.Left or Keys.Right)SelectDay(index+(e.KeyCode==Keys.Left?-1:1));
        base.OnKeyDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var theme=ThemeStyling.Current;
        decimal min=days.Min(d=>d.Balance),max=days.Max(d=>d.Balance);
        float Y(decimal value)=>10+(float)((max-value)/Math.Max(.01m,max-min))*(Height-20);
        var points=days.Select((d,i)=>new PointF(10+i*(Width-20f)/(days.Length-1),Y(d.Balance))).ToArray();
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        using var pen=new Pen(theme.Accent,2.5f);
        using var guide=new Pen(Color.FromArgb(110,theme.Secondary)){DashStyle=DashStyle.Dash};
        if(min<0&&max>=0)g.DrawLine(guide,0,Y(0),Width,Y(0));
        g.DrawLines(pen,points);
        var mark=points[index];
        g.DrawLine(guide,mark.X,0,mark.X,Height);
        using var ink=new SolidBrush(days[index].Balance<0?theme.Negative:theme.Accent);
        g.FillEllipse(ink,mark.X-5,mark.Y-5,10,10);
    }
}
