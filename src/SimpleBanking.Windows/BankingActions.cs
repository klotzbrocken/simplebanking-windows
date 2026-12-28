using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SimpleBanking;

internal sealed partial class MainWindow
{
    bool bankBusy;
    internal event Action<string>? BankApprovalNeeded;
    readonly BankReadAccess bankReadAccess=new();
    internal void ExitDemoMode()
    {
        if(!demo||bankBusy)return;
        if(launchedInDemo)
        {
            LiveSetupRequested?.Invoke();
            return;
        }

        SetHeaderLayers(default);
        foreach(var form in OwnedForms.Where(form=>form is not SidebarWindow).ToArray())form.Close();
        CloseSidebarDashboard();
        bankReadAccess.Clear();
        demo=false;
        password=null;
        data=new();
        hiddenBalance=false;
        sidebarCategory=null;
        bookingFilters.Clear();
        Text="simplebanking";
        Preferences=AppPreferences.Load();
        ApplyPreferences();
        Populate();
        OpenMainWindow();
    }
    void AddBank()
    {
        if (bankBusy) return;
        if(demo)
        {
            ExitDemoMode();
            return;
        }
                if (!RequireUnlocked()) return;
        if (data.Yaxi == null) data.Yaxi = new(false);
        using var setup = new BankSetupWindow(data.Yaxi);
        if (setup.ShowDialog(this) != DialogResult.OK || setup.Connection == null) return;
        data.Connections.Add(setup.Connection); data.Accounts.AddRange(setup.Accounts);
        if(setup.AvailableTanMethods.Count>0)data.OfferedTanMethods[setup.Connection.Id]=setup.AvailableTanMethods;
        Save(); Populate();
        RefreshBankRange(null,true,setup.Accounts.ToArray());
    }
    void RefreshBank() => RefreshBankRange(null);
    void RefreshBankInBackground() => RefreshBankRange(null,false);
    bool refreshBatchActive;
    async void RefreshBankRange(DateOnly? historyFrom,bool allowInteractive=true,Account[]? initial=null)
    {
        if(refreshBatchActive||bankBusy||!RequireUnlocked())return;
        if(demo){status.Text="Demo-Daten · Kein Netzwerkaufruf.";return;}
        Account[] targets=initial??(unifiedAccounts?data.Accounts.ToArray():SelectedAccount is {} account?[account]:[]);
        var stopped=new HashSet<string>();
        var session = data;
        var epoch = securityEpoch;
        refreshBatchActive=true;
        try
        {
            int refreshed=0;
            foreach(var target in targets)
            {
                if(!Unlocked||bankBusy||epoch!=securityEpoch||!ReferenceEquals(session,data))break;
                if(target.ConnectionId is {} id&&stopped.Contains(id))continue;
                if(await RefreshAccount(target,historyFrom,allowInteractive,initial!=null))refreshed++;
                if(data.Connections.Any(c=>c.Id==target.ConnectionId&&c.ApprovalRequired))stopped.Add(target.ConnectionId!);
            }
            if(targets.Length>1&&Unlocked&&epoch==securityEpoch&&ReferenceEquals(session,data))
                status.Text=$"{refreshed} von {targets.Length} Konten aktualisiert."+
                    (refreshed<targets.Length?" Bitte Hinweise zur Bankfreigabe prüfen.":"");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            if (Unlocked) status.Text = "Bankabruf nicht vollständig gespeichert.";
        }
        finally{refreshBatchActive=false;}
    }

    async Task<bool> RefreshAccount(Account account,DateOnly? historyFrom,bool allowInteractive,bool initial)
    {


        if (data.Yaxi is not { } settings || data.Connections.FirstOrDefault(c => c.Id == account.ConnectionId) is not { } connection)
        { if(allowInteractive)MessageBox.Show(this, "Bankverbindung oder Yaxi-Konfiguration fehlt."); return false; }
        if(!allowInteractive&&connection.ApprovalRequired)return false;
        bankBusy = true; accounts.Enabled = false;HashSet<string> categorizeIds=[];bool refreshedAccount=false;
        try {
            using var client = new YaxiClient(settings.Integration); using var tickets = new TicketClient(); using var callback = new LoopbackCallback();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));bankCancellation=timeout;
            var flow = new BankFlow(client);
            async Task<JsonObject> Run(string service, JsonObject request, JsonNode? ticketData = null) {
                var result=await bankReadAccess.RunAsync(connection,service,request,()=>tickets.IssueAsync(service,ticketData,timeout.Token),
                    next=>flow.RunAsync(next,service,r=>PromptBankApproval(connection,client,next["ticket"]!.GetValue<string>(),callback,r,timeout.Token),timeout.Token,allowInteractive),timeout.Token,allowInteractive);
                if (result["connectionData"] is JsonArray) {
                    connection = BankReadAccess.UpdatedConsent(connection,result);
                    var i = data.Connections.FindIndex(c => c.Id == connection.Id); data.Connections[i] = connection; Save();
                }
                timeout.Token.ThrowIfCancellationRequested();
                return result;
            }
            status.Text = "Kontostand wird abgerufen …";
            var balances = await Run("Balances", new JsonObject { ["op"] = "balances", ["accounts"] = new JsonArray(new JsonObject { ["iban"] = account.Iban, ["currency"] = account.Currency }) });
            var payload = TicketClient.DecodeJwt(balances["jwt"]!.GetValue<string>())["data"]!["data"]!;
            var amount = BankMapping.SelectBalance(payload,account,out bool booked,out bool creditIncluded);
            if (amount == null) throw new InvalidDataException("Kein gebuchter Saldo für dieses Konto und diese Währung erhalten.");
            var index = data.Accounts.FindIndex(a => a.Id == account.Id); data.Accounts[index] = account with { Balance = amount.Value, BalanceKnown = true, BalanceFetchedAt = DateTimeOffset.UtcNow, BalanceIsBooked=booked,CreditIncluded=creditIncluded }; Save();
            status.Text = "Umsätze werden abgerufen …";
            var to = DateOnly.FromDateTime(DateTime.Today);var from = historyFrom ?? (initial?to.AddDays(-179):BankReadAccess.AutomaticFrom(to));
            Task<JsonObject> GetTransactions()=>Run("Transactions", new JsonObject { ["op"] = "transactions" }, new JsonObject {
                ["account"] = new JsonObject { ["iban"] = account.Iban, ["currency"] = account.Currency }, ["range"] = new JsonObject { ["from"] = from.ToString("yyyy-MM-dd"), ["to"] = to.ToString("yyyy-MM-dd") } });
            JsonObject transactions;
            try{transactions=await GetTransactions();}
            catch(YaxiException error) when(initial&&error.ErrorType is "PeriodOutOfBounds" or "Canceled")
            {
                from=BankReadAccess.AutomaticFrom(to);
                transactions=await GetTransactions();
            }
            var tx = TicketClient.DecodeJwt(transactions["jwt"]!.GetValue<string>())["data"]!["data"] as JsonArray
                ?? throw new InvalidDataException("Keine vollständige Umsatzliste erhalten.");
            var entries = BankMapping.Entries(tx, account);
            // Capture current user edits after the asynchronous fetch has completed.
            var previous = data.Entries.Where(e => e.AccountId == account.Id).ToDictionary(e => e.Id);
            var oldEntries=data.Entries;var oldUnmatched=data.UnmatchedEnrichments;var oldAccount=data.Accounts[index];var oldAssignments=new Dictionary<string,string>(data.RecurringAssignments);
            var refreshed=BookingEnrichment.Refresh(oldEntries,oldUnmatched,entries,account.Id,from,to);
            bool hasNewBookings=entries.Any(e=>!previous.ContainsKey(e.Id));
            var connectionIndex=data.Connections.FindIndex(c=>c.Id==connection.Id);
            var oldConnection=data.Connections[connectionIndex];
            var priorDebitState = data.DirectDebitStates.GetValueOrDefault(account.Id);
            var (debitState, debitAlerts) = DirectDebitWatch.Check(refreshed.Entries.Where(e=>e.AccountId==account.Id), priorDebitState,
                data.DirectDebitVigilantUntil > DateTimeOffset.UtcNow, to);
            try {
                data.Entries=refreshed.Entries;data.UnmatchedEnrichments=refreshed.Unmatched;
                var oldest=entries.Where(e=>!e.Pending&&e.Date<=to).Select(e=>(DateOnly?)e.Date).Min();
                var coverage=oldAccount.HistoryFrom is {} known && (oldest==null||known<oldest)?known:oldest;
                data.Accounts[index]=OwnPartyRegistry.Learn(oldAccount,tx) with { HistoryFrom=coverage };
                ApplyMerchantRules();
                data.Connections[connectionIndex]=connection with{ApprovalRequired=false};
                data.DirectDebitStates[account.Id]=debitState;
                Save();
            } catch {
                if (priorDebitState == null) data.DirectDebitStates.Remove(account.Id);
                else data.DirectDebitStates[account.Id] = priorDebitState;
                data.Entries=oldEntries;data.UnmatchedEnrichments=oldUnmatched;data.RecurringAssignments=oldAssignments;data.Accounts[index]=oldAccount;data.Connections[connectionIndex]=oldConnection;throw;}
            Populate(); if(hasNewBookings)NewBookings?.Invoke();
            if (data.DirectDebitWatchEnabled && debitAlerts.Count > 0) DirectDebitsDetected?.Invoke(debitAlerts);
            status.Text = "Aktualisiert · " + DateTime.Now.ToString("g") + ".";
            refreshedAccount=true;
            NotifyImportant();
            categorizeIds=entries.Where(e=>!previous.ContainsKey(e.Id)).Select(e=>e.Id).ToHashSet();
        }
        catch (Exception error) when(error is BankApprovalRequiredException || error is YaxiException {ErrorType: "InvalidCredentials" or "ServiceBlocked" or "AccessExceeded" or "Unauthorized" or "Canceled"}) {
            var connectionIndex=data.Connections.FindIndex(c=>c.Id==connection.Id);
            if(connectionIndex>=0){data.Connections[connectionIndex]=connection with{ApprovalRequired=true};Save();}
            Populate();status.Text=connection.Name+" · "+error.Message+" Automatischer Abruf pausiert.";
            BankApprovalNeeded?.Invoke(connection.Name);
        }
        catch (Exception e) { status.Text = e is YaxiException or InvalidDataException or OperationCanceledException ? e.Message : "Bankabruf fehlgeschlagen: " + e.GetType().Name; Populate(); }
        finally { bankBusy = false; bankCancellation=null; accounts.Enabled = true; if(forceLockPending){forceLockPending=false;Lock();} }
        if(refreshedAccount&&Unlocked&&DateTimeOffset.UtcNow-data.StandingOrderAttempts.GetValueOrDefault(account.Id)>TimeSpan.FromDays(7)&&
            (data.StandingOrders.GetValueOrDefault(account.Id)?.FetchedAt??DateTimeOffset.MinValue)<DateTimeOffset.UtcNow.AddDays(-7))
        {
            data.StandingOrderAttempts[account.Id]=DateTimeOffset.UtcNow;
            Save();
            try { await FetchStandingOrders(this,account,CancellationToken.None,false); }
            catch(YaxiException e) when(e.ErrorType is "InvalidCredentials" or "ServiceBlocked" or "AccessExceeded" or "Unauthorized")
            {
                if(!Unlocked)return refreshedAccount;
                int index=data.Connections.FindIndex(c=>c.Id==connection.Id);
                if(index>=0){data.Connections[index]=data.Connections[index] with{ApprovalRequired=true};Save();}
                status.Text=connection.Name+" · Automatischer Abruf bis zur neuen Bankfreigabe pausiert.";
                BankApprovalNeeded?.Invoke(connection.Name);
            }
            catch(Exception e) when(e is BankApprovalRequiredException or YaxiException or IOException or InvalidDataException or OperationCanceledException or HttpRequestException or System.Text.Json.JsonException or FormatException or InvalidOperationException)
            {
                if(Unlocked)status.Text="Umsätze aktualisiert · Daueraufträge bei Bedarf manuell abrufen.";
            }
        }
        await AutomaticallyCategorize(account.Id,categorizeIds);
        return refreshedAccount;
    }
}

internal static class BankMapping
{
    public static decimal? Balance(JsonNode payload, Account account,DateTimeOffset? now=null) =>
        Balance(payload,account,out _,now);

    internal static decimal? Balance(JsonNode payload, Account account,out bool booked,DateTimeOffset? now=null)=>SelectBalance(payload,account,out booked,out _,now);
    internal static decimal? SelectBalance(JsonNode payload, Account account,out bool booked,out bool creditIncluded,DateTimeOffset? now=null)
    {
        var matched = payload["balances"]?.AsArray().FirstOrDefault(b => BankingRules.NormalizeIban(b?["account"]?["iban"]?.GetValue<string>() ?? "") == account.Iban);
        var instant=now??DateTimeOffset.UtcNow;
        var selected=matched?["balances"]?.AsArray()
            .Where(b=>b?["currency"]?.GetValue<string>()==account.Currency&&b?["balanceType"]?.GetValue<string>() is "Booked" or "Available")
            .Select(b=>new{Row=b!,At=BalanceDate(b!["dateTime"])})
            .Where(b=>b.At==null||b.At<=instant)
            .OrderBy(b=>b.Row["creditLimitIncluded"]?.GetValue<bool>()==true)
            .ThenByDescending(b=>b.At)
            .ThenBy(b=>b.Row["balanceType"]!.GetValue<string>()!="Booked").FirstOrDefault();
        creditIncluded=selected?.Row["creditLimitIncluded"]?.GetValue<bool>()==true;
        booked = selected?.Row["balanceType"]?.GetValue<string>() == "Booked";
        return selected==null?null:BankAmount.Parse(selected.Row["amount"]?.GetValue<string>());
    }
    static DateTimeOffset? BalanceDate(JsonNode? node) {
        if(node==null)return null;
        if(!DateTimeOffset.TryParse(node.GetValue<string>(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var value))throw new InvalidDataException("Ungültiger Saldo-Stichtag.");
        return value;
    }
    public static List<Entry> Entries(JsonArray input, Account account)
    {
        var output = new List<Entry>(); var occurrences = new Dictionary<string, int>();
        foreach (var n in input) {
            if (n == null) throw new InvalidDataException("Leere Buchung.");
            var amount = BankAmount.Parse(n["amount"]?["amount"]?.GetValue<string>());
            var currency = n["amount"]!["currency"]!.GetValue<string>();
            if (currency != account.Currency) throw new InvalidDataException("Fremdwährung in Kontoumsätzen; Abgleich abgebrochen.");
            var dateText = n["bookingDate"]?.GetValue<string>() ?? n["valueDate"]?.GetValue<string>() ?? n["transactionDate"]?.GetValue<string>();
            if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw new InvalidDataException("Buchungsdatum fehlt oder ist ungültig.");
            var isPending=string.Equals(n["status"]?.GetValue<string>(),"Pending",StringComparison.OrdinalIgnoreCase);
            string dateSource=n["bookingDate"]!=null?"bookingDate":n["valueDate"]!=null?"valueDate":"transactionDate";
            if(isPending&&amount<0&&(account.BankName??account.Name).Contains("ING",StringComparison.OrdinalIgnoreCase)&&
                DateOnly.TryParseExact(n["transactionDate"]?.GetValue<string>(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var purchase)&&
                date.DayNumber-purchase.DayNumber==14){date=purchase;dateSource="transactionDate";}
            var party = n[amount < 0 ? "creditor" : "debtor"];
            var merchant = party?["name"]?.GetValue<string>() ?? "Unbekannt";
            var purpose = n["remittanceInformation"] is JsonArray remittance ? string.Join(" ", remittance.Select(r => r?.GetValue<string>())) : "";
            var reference = n["accountServicerReference"]?.GetValue<string>() ?? n["entryReference"]?.GetValue<string>() ?? n["transactionId"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(reference) || reference == "NOTPROVIDED") reference = null;
            var key = reference != null ? account.Id + "|ref|" + reference : JsonSerializer.Serialize(new { account.Id, date, amount, currency, merchant, purpose, iban = party?["iban"]?.GetValue<string>() });
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            occurrences.TryGetValue(hash, out var count); occurrences[hash] = ++count;
            var id = hash + ":" + count;
            DateOnly? valueDate = DateOnly.TryParseExact(n["valueDate"]?.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : null;
            output.Add(new(id, account.Id, date, amount, currency, merchant, purpose, "Unkategorisiert",
                isPending,
                ValueDate: valueDate, CounterpartyIban: party?["iban"]?.GetValue<string>() ?? "", CounterpartyBic: party?["bic"]?.GetValue<string>() ?? "",
                AdditionalInformation: n["additionalInformation"]?.GetValue<string>() ?? "", PurposeCode: n["purposeCode"]?.GetValue<string>() ?? "", BankCounterpartyName: party?["name"]?.GetValue<string>() ?? "", EndToEndId: n["endToEndId"]?.GetValue<string>() ?? "",
                BankTransactionCode: BankBookingCode.Compact(n["bankTransactionCodes"]??n["bankTransactionCode"]),DateSource:dateSource,
                BankRecord:n.ToJsonString(),MandateId:n["mandateId"]?.GetValue<string>()??"",CreditorId:n["creditorId"]?.GetValue<string>()??"",
                UltimateCounterparty:party?["ultimate"]?.GetValue<string>()));
        }
        return output;
    }
}
