using System.Globalization;

namespace SimpleBanking;

internal sealed record BalanceMonth(DateOnly Month,decimal Income=0,decimal Expenses=0)
{
    internal decimal Net=>Income-Expenses;
}

internal sealed partial class MainWindow
{
    internal int CardView(bool flyout)
    {
        if(IsLocked||!Theme.IsDefault||(flyout&&AllAccountsSelected))return 0;
        int mode=Preferences.BalanceCardView;
        if(mode==2&&(AllAccountsSelected||SelectedAccount==null||
            (SelectedAccount.BankName??SelectedAccount.Name).Contains("paypal",StringComparison.OrdinalIgnoreCase)))return 0;
        return mode is 1 or 2?mode:0;
    }

    internal void CycleCardView(bool flyout)
    {
        int next=(CardView(flyout)+1)%3;
        int previous=Preferences.BalanceCardView;
        Preferences.BalanceCardView=next;
        if(CardView(flyout)!=next)Preferences.BalanceCardView=0;
        if(Preferences.BalanceCardView==previous)return;
        Preferences.Save();
        BalanceChanged?.Invoke();
    }

    internal BalanceMonth[] CardMonths(DateOnly first,int count)
    {
        var account=SelectedAccount;
        if(account==null||(AllAccountsSelected&&CurrentBalance==null))return [];
        var today=DateOnly.FromDateTime(DateTime.Today);
        var months=Enumerable.Range(0,count).Select(offset=>new BalanceMonth(first.AddMonths(offset))).ToArray();
        var ownIbans=data.Accounts.Select(item=>BankingRules.NormalizeIban(item.Iban)).Where(iban=>iban.Length>0).ToHashSet();
        var savings=CurrentRecurring.Payments.Where(payment=>payment.Category=="savings").SelectMany(payment=>payment.EntryIds).ToHashSet();
        int earliest=count;
        foreach(var entry in data.Entries)
        {
            if(entry.Pending||entry.Date>today||entry.Currency!=account.Currency||(!AllAccountsSelected&&entry.AccountId!=account.Id))continue;
            int index=(entry.Date.Year-first.Year)*12+entry.Date.Month-first.Month;
            earliest=Math.Min(earliest,Math.Max(0,index));
            if(index<0||index>=count)continue;
            bool ownTransfer=!Mmi.IsDirectDebit(entry)&&(entry.MerchantSource=="own_account"||ownIbans.Contains(BankingRules.NormalizeIban(entry.CounterpartyIban)));
            if(AllAccountsSelected&&ownTransfer)continue;
            if(entry.Amount<0&&!ownTransfer&&(Mmi.Kind(entry)=="savings"||savings.Contains(entry.Id)))continue;
            if(entry.Amount>0)months[index]=months[index] with{Income=months[index].Income+entry.Amount};
            else months[index]=months[index] with{Expenses=months[index].Expenses-entry.Amount};
        }
        return months[earliest..];
    }

    internal decimal ConfiguredIncome=>SelectedAccount is {} account?Preferences.FinanceFor(account.Id).SalaryAmount:0;
}

internal static class BalanceCardViews
{
    internal static void DrawPaydayCalendar(Graphics graphics,RectangleF area,MainWindow owner)
    {
        var today=DateOnly.FromDateTime(DateTime.Today);
        var summary=owner.CurrentRecurring;
        var theme=owner.Theme;
        using var font=theme.Font(12);
        using var ink=new SolidBrush(theme.Ink);
        using var muted=new SolidBrush(theme.Secondary);
        using var accent=new SolidBrush(theme.Accent);
        using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        if(summary.CycleEnd is not {} payday||payday<=today||(!summary.SalarySeen&&owner.ConfiguredIncome<=0))
        {
            graphics.DrawString("Kalender bis Gehalt",font,ink,area.Location);
            graphics.DrawString("Kein Gehaltstermin erkannt",font,muted,area.X,area.Y+18);
            return;
        }

        int days=payday.DayNumber-today.DayNumber;
        graphics.DrawString($"Gehalt am {payday:dd.MM.} · in {days} Tagen",font,ink,area.Location);
        float cellWidth=area.Width/7;
        for(int i=0;i<=Math.Min(days,34);i++)
        {
            var date=today.AddDays(i);
            var cell=new RectangleF(area.X+i%7*cellWidth,area.Y+19+i/7*17,cellWidth,17);
            if(date==payday)graphics.DrawEllipse(Pens.Gray,cell.X+(cellWidth-16)/2,cell.Y,16,16);
            graphics.DrawString(date.ToString("dd"),font,date==today||date==payday?accent:ink,cell,center);
        }
    }

    internal static void Draw(Graphics graphics,RectangleF area,MainWindow owner,int view,bool flyout)
    {
        if(area.Width<65||area.Height<40)return;
        var today=DateOnly.FromDateTime(DateTime.Today);
        var theme=owner.Theme;
        using var font=theme.Font(10);
        using var ink=new SolidBrush(theme.Ink);
        using var positive=new SolidBrush(theme.Positive);
        using var negative=new SolidBrush(theme.Negative);
        using var neutral=new SolidBrush(theme.Secondary);
        string currency=owner.FlyoutAccounts().ElementAtOrDefault(owner.SelectedAccountIndex)?.Currency??"EUR";
        if(view==1)
        {
            int count=!flyout&&area.Width>=285?6:3;
            var first=new DateOnly(today.Year,today.Month,1).AddMonths(1-count);
            var months=owner.CardMonths(first,count);
            graphics.DrawString("Einnahmen / Ausgaben",font,ink,area.X,area.Y);
            if(months.Length==0)
            {
                graphics.DrawString("Keine Buchungen",font,neutral,area.X,area.Y+15);
                return;
            }
            decimal max=Math.Max(1,months.Max(month=>Math.Max(month.Income,month.Expenses)));
            float column=area.Width/count;
            bool details=count==6&&area.Height>=46;
            float baseline=area.Bottom-(details?25:14);
            float barHeight=Math.Max(1,baseline-area.Y-14);
            using var ongoingExpense=new SolidBrush(Color.FromArgb(105,theme.Negative));
            using var labelFormat=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
            for(int i=0;i<months.Length;i++)
            {
                var month=months[i];
                bool ongoing=month.Month.Month==today.Month&&month.Month.Year==today.Year;
                float x=area.X+i*column, income=(float)(months[i].Income/max)*barHeight, expenses=(float)(months[i].Expenses/max)*barHeight;
                float bar=Math.Min(10,column/4);
                graphics.FillRectangle(positive,x+3,baseline-income,bar,income);
                graphics.FillRectangle(ongoing?ongoingExpense:negative,x+bar+5,baseline-expenses,bar,expenses);
                graphics.DrawString(month.Month.ToString("MMM",CultureInfo.GetCultureInfo("de-DE")),font,ink,x,baseline+1);
                if(details)graphics.DrawString(ongoing?"läuft":UiFormat.Money(month.Net,currency),font,neutral,
                    new RectangleF(x,baseline+12,column,13),labelFormat);
            }
            return;
        }
        var summary=owner.CurrentRecurring;
        decimal incomeAmount=owner.ConfiguredIncome;
        if(summary.CycleStart is not {} start||summary.CycleEnd is not {} end||summary.Outstanding is not {} outstanding||
            !summary.SalarySeen&&incomeAmount<=0)
        {
            graphics.DrawString("Kalender bis Gehalt",font,ink,area.X,area.Y);
            graphics.DrawString("Kein regelmäßiger Geldeingang erkannt",font,neutral,
                new RectangleF(area.X,area.Y+15,area.Width,area.Height-15));
            return;
        }
        bool showLabels=area.Width>=210&&area.Height>=46;
        string amount=UiFormat.Money(Math.Abs(outstanding),currency);
        string title=$"Bis zum Gehalt · {end:dd.MM.}";
        graphics.DrawString(showLabels?title+" · "+amount:title,font,ink,area.X,area.Y);
        if(!showLabels)graphics.DrawString(amount,font,ink,area.X,area.Y+13);
        using var line=new Pen(theme.Secondary);
        float axis=area.Bottom-17;
        graphics.DrawLine(line,area.X+3,axis,area.Right-4,axis);
        var labels=new List<RectangleF>();
        foreach(var payment in RecurringCosts.OutstandingPayments(summary.Payments,start,end,includeSavings:true)
            .OrderByDescending(payment=>payment.AverageAmount))
        {
            var day=RecurringCosts.NextExpected(payment);
            float x=area.X+3+(area.Width-7)*Math.Clamp((float)(day.DayNumber-today.DayNumber)/Math.Max(1,end.DayNumber-today.DayNumber),0,1);
            var brush=payment.Category=="savings"?neutral:negative;
            graphics.FillEllipse(brush,x-3,axis-3,6,6);
            if(!showLabels)continue;
            float width=Math.Min(area.Width,graphics.MeasureString(payment.Merchant,font).Width+3);
            var label=new RectangleF(Math.Clamp(x-width/2,area.Left,area.Right-width),axis-13,width,12);
            if(labels.Any(previous=>previous.IntersectsWith(label)))continue;
            using var format=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
            graphics.DrawString(payment.Merchant,font,brush,label,format);
            labels.Add(label);
        }
        string expected=end.ToString("dd.MM.")+(incomeAmount>0?" · "+UiFormat.Money(incomeAmount,currency):"");
        graphics.DrawString("Heute",font,neutral,area.X,axis+4);
        using var right=new StringFormat{Alignment=StringAlignment.Far,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
        graphics.DrawString(expected,font,ink,new RectangleF(area.X,axis+4,area.Width,13),right);
    }
}
