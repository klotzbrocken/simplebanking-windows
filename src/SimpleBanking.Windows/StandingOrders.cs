using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace SimpleBanking;

internal sealed class StandingOrdersClient : IDisposable
{
    readonly Process process;
    internal static bool Available => File.Exists(Path.Combine(AppContext.BaseDirectory,"sb_standing_orders.exe"));

    internal StandingOrdersClient(bool integration)
    {
        var executable=Path.Combine(AppContext.BaseDirectory,"sb_standing_orders.exe");
        if(!Available)throw new InvalidOperationException("Dieser Build enthält den YAXI-Dauerauftragsdienst nicht.");
        var start=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8
        };
        if(integration)start.ArgumentList.Add("--integration");
        process=Process.Start(start)??throw new InvalidOperationException("Der YAXI-Dauerauftragsdienst konnte nicht gestartet werden.");
    }

    internal async Task<JsonObject> CallAsync(JsonObject request,CancellationToken cancellation)
    {
        using var interrupt=cancellation.Register(Stop);
        try
        {
            await process.StandardInput.WriteLineAsync(request.ToJsonString().AsMemory(),cancellation).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellation).ConfigureAwait(false);
            var line=await process.StandardOutput.ReadLineAsync(cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if(line==null)throw new YaxiException("BridgeError","Der YAXI-Dauerauftragsdienst hat keine Antwort geliefert.");
            var result=JsonNode.Parse(line)?.AsObject()??throw new InvalidDataException("Ungültige Antwort des Dauerauftragsdienstes.");
            if(result["kind"]?.GetValue<string>()=="error")throw YaxiClient.MapError(result);
            return result;
        }
        catch(IOException) when(cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
    }

    void Stop()
    {
        try {if(!process.HasExited)process.Kill();}
        catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception) {}
    }

    public void Dispose()
    {
        Stop();
        process.Dispose();
    }
}

public sealed record StandingOrder(string Recipient,decimal Amount,string Currency,DateOnly Start,DateOnly? End,
    int? Days,int? Months,int[] VariableMonths,int? Day,string Purpose,string? ExecutionRule,string? Iban=null)
{
    internal static StandingOrder Parse(JsonNode row)
    {
        static string Required(JsonNode node,string field) =>
            node[field]?.GetValue<string>()??throw new InvalidDataException("Die Bankantwort enthält keinen Wert für "+field+".");
        var amount=row["amount"]??throw new InvalidDataException("Betrag des Dauerauftrags fehlt.");
        var frequency=row["frequency"];
        return new(row["creditor"]?["name"]?.GetValue<string>()??"Unbekannter Empfänger",
            decimal.Abs(decimal.Parse(Required(amount,"amount"),CultureInfo.InvariantCulture)),
            Required(amount,"currency"),DateOnly.ParseExact(Required(row,"startDate"),"yyyy-MM-dd",CultureInfo.InvariantCulture),
            row["endDate"] is {} end?DateOnly.ParseExact(end.GetValue<string>(),"yyyy-MM-dd",CultureInfo.InvariantCulture):null,
            frequency?["days"]?.GetValue<int>(),frequency?["months"]?.GetValue<int>(),
            (frequency?["variableMonths"] as JsonArray)?.Select(month=>month!.GetValue<int>()).ToArray()??[],
            row["day"]?.GetValue<int>(),string.Join(" ",(row["remittanceInformation"] as JsonArray)?
                .Select(part=>part?.GetValue<string>())??[]),row["executionRule"]?.GetValue<string>(),row["creditor"]?["iban"]?.GetValue<string>());
    }

    internal string Cadence => Days==1 ? "Täglich" : Days is >1 ? $"Alle {Days} Tage" :
        Months==1 ? "Monatlich" : Months is >1 ? $"Alle {Months} Monate" :
        VariableMonths.Length>0 ? "Monate "+string.Join(", ",VariableMonths) : "Unbekannt";

    internal DateOnly? Next(DateOnly today)
    {
        var from=today>Start?today:Start;
        var until=End??DateOnly.MaxValue;
        if(from>until)return null;
        if(Days is >0 and var days)
        {
            long elapsed=from.DayNumber-Start.DayNumber;
            long next=Start.DayNumber+(elapsed+days-1)/days*days;
            return next<=until.DayNumber?DateOnly.FromDayNumber((int)next):null;
        }
        if(Months is not >0 && !VariableMonths.Any(month=>month is >=1 and <=12))return null;
        int Anchor(DateOnly date)=>date.Year*12+date.Month-1;
        int start=Anchor(Start), step=Months is >0 and <=120000?Months.Value:1;
        int cursor=start+(Anchor(from)-start)/step*step;
        for(;cursor<=Anchor(until);cursor+=step)
        {
            int month=cursor%12+1,year=cursor/12;
            if(VariableMonths.Length>0&&!VariableMonths.Contains(month))continue;
            var day=new DateOnly(year,month,Math.Clamp(Day??Start.Day,1,DateTime.DaysInMonth(year,month)));
            if(day>=from)return day<=until?day:null;
        }
        return null;
    }
}

public sealed record StandingOrdersSnapshot(DateTimeOffset FetchedAt,List<StandingOrder> Orders);

internal sealed partial class MainWindow
{
    internal void OpenStandingOrders()
    {
        if(!RequireUnlocked()||SelectedAccount is not {} account||AllAccountsSelected)return;
        using var dialog=new Form {Text="Daueraufträge · "+account.Name,ClientSize=new Size(820,450),StartPosition=FormStartPosition.CenterParent};
        using var cancellation=new CancellationTokenSource();
        dialog.FormClosed+=(_,_)=>cancellation.Cancel();
        var table=DashboardWindow.Table(["Empfänger","Betrag","Rhythmus","Nächster Termin¹","Verwendungszweck"]);
        var controls=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=false};
        var info=DashboardWindow.Label("");
        var refresh=DashboardWindow.ActionButton("Bei der Bank abrufen",()=>{});
        int epoch=Volatile.Read(ref securityEpoch);
        void LoadCache()
        {
            table.Rows.Clear();
            if(!data.StandingOrders.TryGetValue(account.Id,out var cached))
            {
                info.Text=demo?"Demo · Keine Bankverbindung":"Noch kein Bankabruf";
                return;
            }
            var today=DateOnly.FromDateTime(DateTime.Today);
            foreach(var order in cached.Orders)
                table.Rows.Add(order.Recipient,BalancesHidden?"••••":UiFormat.Money(order.Amount,order.Currency),order.Cadence,
                    order.Next(today)?.ToString("dd.MM.yyyy")??"—",order.Purpose);
            info.Text=demo?"Demo · Beispieldaten":
                (cached.Orders.Count==0?"Keine Daueraufträge · ":"")+"Abgerufen "+cached.FetchedAt.LocalDateTime.ToString("g");
        }
        refresh.Enabled=!demo&&StandingOrdersClient.Available;
        refresh.Click+=async (_,_) =>
        {
            refresh.Enabled=false;
            try {await FetchStandingOrders(dialog,account,cancellation.Token);if(!dialog.IsDisposed)LoadCache();}
            catch(Exception error) when(error is YaxiException or IOException or InvalidDataException or InvalidOperationException or
                FormatException or OverflowException or System.Text.Json.JsonException or OperationCanceledException or System.ComponentModel.Win32Exception)
            {
                if(!dialog.IsDisposed)info.Text=error is OperationCanceledException?"Abruf abgebrochen.":error.Message;
            }
            finally {if(!dialog.IsDisposed&&Unlocked&&epoch==Volatile.Read(ref securityEpoch))refresh.Enabled=true;}
        };
        controls.Controls.Add(refresh);
        controls.Controls.Add(info);
        var note=DashboardWindow.Label("¹ Vertraglicher Termin. Feiertage und Bankarbeitstage können die Ausführung verschieben.",11);
        note.Dock=DockStyle.Bottom;
        dialog.Controls.Add(table);
        dialog.Controls.Add(controls);
        dialog.Controls.Add(note);
        LoadCache();
        if(!demo&&!StandingOrdersClient.Available)info.Text="Dauerauftragsdienst fehlt in diesem Build.";
        dialog.ShowDialog(this);
    }

    async Task FetchStandingOrders(Form dialog,Account account,CancellationToken cancellation)
    {
        if(!Unlocked||bankBusy||data.Yaxi is not {} settings||
            data.Connections.Find(connection=>connection.Id==account.ConnectionId) is not {} connection)
            throw new InvalidOperationException("Für dieses Konto ist derzeit kein Bankabruf möglich.");
        bankBusy=true;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        bankCancellation=timeout;
        try
        {
            using var client=new StandingOrdersClient(settings.Integration);
            using var tickets=new TicketClient(settings);
            using var callback=new LoopbackCallback();
            string ticket=await tickets.IssueAsync("StandingOrders",
                new JsonObject{["account"]=new JsonObject{["iban"]=account.Iban,["currency"]=account.Currency}},timeout.Token);
            var request=new JsonObject
            {
                ["op"]="standingOrders",["ticket"]=ticket,
                ["credentials"]=new JsonObject{["connectionId"]=connection.ProviderId,
                    ["userId"]=string.IsNullOrEmpty(connection.UserId)?null:connection.UserId,
                    ["password"]=string.IsNullOrEmpty(connection.Password)?null:connection.Password,
                    ["connectionData"]=System.Text.Json.JsonSerializer.SerializeToNode(connection.ConnectionData)}
            };
            var result=await new BankFlow(client.CallAsync).RunAsync(request,"StandingOrders",challenge=>
            {
                var offered=TanMethods.Offered(challenge);
                if(offered.Count>0)data.OfferedTanMethods[connection.Id]=offered;
                return BankDialogs.Prompt(dialog,client.CallAsync,ticket,callback,challenge,timeout.Token,
                    TanMethods.SelectedIndex(offered,data.PreferredTanMethods.GetValueOrDefault(connection.Id)));
            },timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            string jwt=result["jwt"]?.GetValue<string>()??throw new InvalidDataException("Die Bankantwort enthält keinen Ergebnisnachweis.");
            var rows=TicketClient.DecodeJwt(jwt)["data"]?["data"] as JsonArray
                ??throw new InvalidDataException("Die Bank hat keine vollständige Dauerauftragsliste geliefert.");
            var orders=rows.Select(row=>StandingOrder.Parse(row??throw new InvalidDataException("Leerer Dauerauftrag."))).ToList();
            var saved=data.StandingOrders;
            data.StandingOrders=new(saved){[account.Id]=new(DateTimeOffset.UtcNow,orders)};
            try {Save();}
            catch {data.StandingOrders=saved;throw;}
            recurringCache.Remove(account.Id);
            RefreshEntries();
        }
        finally
        {
            bankBusy=false;
            bankCancellation=null;
            if(forceLockPending){forceLockPending=false;Lock();}
        }
    }
}
