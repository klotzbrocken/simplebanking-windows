using System.Text.Json.Nodes;

namespace SimpleBanking;

internal static class Mac250Tests
{
    internal static void Register(Action<string, Action> test)
    {
        static void Check(bool success)
        {
            if (!success) throw new InvalidOperationException("2.5.0 regression");
        }

        test("Direct debit watch seeds silently and distinguishes creditor IDs sharing an IBAN", () =>
        {
            var today = new DateOnly(2026, 12, 6);
            var prior = new Entry("old", "a", today.AddDays(-1), -5, "EUR", "Shop", "", "",
                CreditorId: "ID1", CounterpartyIban: "DE123");
            var baseline = DirectDebitWatch.Check([prior], null, false, today);
            var next = prior with { Id = "new", CreditorId = "ID2", Date = today };
            var card = next with { Id = "card", CreditorId = "ID3", BankTransactionCode = "SWIFT:DDT;GVC:106" };
            var pending = next with { Id = "pending", CreditorId = "ID4", Pending = true };
            Check(baseline.Alerts.Count == 0);
            var result = DirectDebitWatch.Check([next, card, pending], baseline.State, false, today);
            Check(result.Alerts.Count == 1 && result.Alerts.Single().Entry == next && result.Alerts.Single().NewCreditor);
            Check(DirectDebitWatch.Check([next], result.State, true, today).Alerts.Count == 0);
            var vigilant = DirectDebitWatch.Check([next with { Id = "again" }], result.State, true, today);
            Check(vigilant.Alerts.Count == 1 && !vigilant.Alerts.Single().NewCreditor);
        });

        test("Demo subscriptions expose stable creditor and mandate identifiers", () =>
        {
            var demo=DemoData.Create();
            var debits=demo.Entries.Where(DirectDebitWatch.IsDebit).ToArray();
            Check(demo.Accounts.All(account=>BankingRules.ValidIban(account.Iban)));
            Check(demo.Entries.Where(entry=>entry.CounterpartyIban.Length>0)
                .All(entry=>BankingRules.ValidIban(entry.CounterpartyIban)));
            Check(debits.All(entry=>entry.CreditorId.StartsWith("DE")&&entry.MandateId.Length>0));
            Check(debits.Select(entry=>entry.Merchant).Distinct().Count()==4);
            Check(debits.GroupBy(entry=>entry.Merchant)
                .All(group=>group.Select(DirectDebitWatch.Creditor).Distinct().Count()==1));
        });

        test("Partial and empty bank responses preserve earlier statements", () =>
        {
            var today=new DateOnly(2026,12,15);
            var old=new Entry("old","a",today.AddMonths(-6),-50,"EUR","Import","","");
            var recent=old with{Id="recent",Date=today};
            var orphan=old with{Id="orphan",Note="Keep"};
            var empty=BookingEnrichment.Refresh([old],[orphan],[],"a",today.AddYears(-1),today);
            Check(empty.Entries.SequenceEqual([old])&&empty.Unmatched.SequenceEqual([orphan]));
            var partial=BookingEnrichment.Refresh([old],[],[recent],"a",today.AddYears(-1),today);
            Check(partial.Entries.Any(e=>e.Id==old.Id)&&partial.Entries.Any(e=>e.Id==recent.Id));
        });

        test("Payment consumes the original draft and only unresolved attempts block retries", () =>
        {
            var original=DemoData.Create().Payments[0].Draft;
            var other=original with{Amount=original.Amount+1};
            var edited=original with{Amount=original.Amount+2};
            List<TransferDraft> drafts=[other,original];
            MainWindow.ConsumeDraft(drafts,original);
            Check(drafts.SequenceEqual([other]));
            var payment=new PaymentRecord("test",edited,DateTimeOffset.UtcNow,"Ausgang unklar",false);
            Check(MainWindow.IsUnresolvedPayment(payment));
            Check(!MainWindow.IsUnresolvedPayment(payment with{State="Fehlgeschlagen"}));
        });
        test("Bank refresh drops outdated copies and preserves annotated and co-delivered copies", () =>
        {
            var day = new DateOnly(2026, 12, 1);
            var old = new Entry("old", "a", day, -5, "EUR", "Bank", "old", "Gebühren",
                BankRecord: """{"accountServicerReference":"real-reference"}""");
            var current = old with { Id = "current", Purpose = "new" };
            var dropped = BookingEnrichment.Refresh([old], [], [current], "a", day, day);
            Check(dropped.Entries.SequenceEqual([current]) && dropped.Unmatched.Count == 0);
            var preserved = BookingEnrichment.Refresh([old with { Note = "Beleg" }], [], [current], "a", day, day);
            Check(preserved.Entries.Count == 2 && preserved.Entries.Single(e => e.Id == "old").Note == "Beleg");
            Check(BookingEnrichment.Refresh([old], [], [old, current], "a", day, day).Entries.Count == 2);
            Check(BankBookingVersions.Key(old with { BankRecord = """{"accountServicerReference":"NOTPROVIDED"}""" }) == null);
        });

        test("Transfer polls the latest bank confirmation context without resubmitting payment", () =>
        {
            const string ticket = "e30.eyJkYXRhIjp7ImlkIjoiYiJ9fQ.sig";
            const string jwt = "e30.eyJkYXRhIjp7InRpY2tldElkIjoiYiJ9fQ.sig";
            static JsonObject Pending(int context) => new()
            {
                ["kind"] = "dialog", ["message"] = "Bitte Banking-App öffnen.",
                ["input"] = new JsonObject
                {
                    ["kind"] = "confirmation", ["pollingDelaySecs"] = 2u,
                    ["context"] = new JsonArray(context)
                }
            };
            var replies = new Queue<JsonObject>([Pending(1), Pending(2), new() { ["kind"]="result", ["jwt"]=jwt }]);
            var operations = new List<string>();
            var contexts = new List<int>();
            var waits = new List<TimeSpan>();
            var messages = new List<string>();
            var flow = new BankFlow((request, _) =>
            {
                operations.Add(request["op"]!.GetValue<string>());
                if (request["context"] is {} context) contexts.Add(context[0]!.GetValue<int>());
                Check(request["ticket"]!.GetValue<string>() == ticket);
                return Task.FromResult(replies.Dequeue());
            }, (delay, _) => { waits.Add(delay); return Task.CompletedTask; });
            flow.RunAsync(new() { ["op"]="transfer", ["ticket"]=ticket }, "Transfer",
                _ => throw new InvalidOperationException("Polling should not require repeated dialog confirmation."),
                CancellationToken.None, approvalProgress: messages.Add).GetAwaiter().GetResult();
            Check(operations.SequenceEqual(["transfer", "confirm", "confirm"]) && contexts.SequenceEqual([1, 2]));
            Check(waits.SequenceEqual([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)]) && messages.Count==1);
        });

        test("Transfer distinguishes definite bank failure from local cancellation and absent approval", () =>
        {
            foreach (string type in new[] { "Canceled", "PaymentFailed" })
            {
                var response = new JsonObject { ["kind"]="error", ["type"]=type, ["message"]="Test" };
                Check(MainWindow.PaymentFailure(YaxiClient.MapError(response)).State=="Fehlgeschlagen");
            }
            Check(MainWindow.PaymentFailure(new OperationCanceledException()).State=="Ausgang unklar");
            Check(MainWindow.PaymentFailure(new YaxiException("ResponseError","Unbekannt")).State=="Ausgang unklar");
            var pending = MainWindow.PaymentFailure(new ApprovalTimedOutException());
            Check(pending.State=="Ausgang unklar" && pending.Detail.StartsWith("Keine Freigabe erhalten"));
        });

        test("MCP overview excludes estimated balances and requires account and analysis scopes", () =>
        {
            var data = new BankData();
            data.Accounts.Add(new("known", "Bank", "", "EUR", 15));
            data.Accounts.Add(new("estimated", "Bank", "", "EUR", 500, BalanceKnown: false));
            var json = System.Text.Json.JsonSerializer.SerializeToNode(LocalAutomation.Query(data, "get_overview", new JsonObject()))!;
            Check(json["total_balance"]!["EUR"]!.GetValue<decimal>() == 15);
            Check(json["accounts_without_bank_balance"]![0]!.GetValue<string>() == "estimated");
            var client = AutomationAccess.Create("Test", ["analysis"], ["known"], 1).Client;
            Check(!AutomationAccess.Tools(client).Contains("get_overview"));
            Check(AutomationAccess.Tools(client with { Scopes = ["accounts", "analysis"] }).Contains("get_overview"));
        });
    }
}
