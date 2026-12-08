using System.Text.Json.Nodes;
namespace SimpleBanking;
internal static class OwnPartyRegistry
{
    // Matches the source's two-word normalization, using only this vault's accounts.
    static string Name(string? value)
    {
        var words=(value??"").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        return words.Length>=2&&words.Take(2).All(word=>word.Any(char.IsLetter)&&word.All(c=>char.IsLetter(c)||c is '-' or '\''))
            ? AssignmentRules.Normalize(string.Join(" ",words.Take(2))) : "";
    }
    internal static bool Contains(IEnumerable<Account> accounts,string? name,string? iban){
        string normalized=BankingRules.NormalizeIban(iban??"");string person=Name(name);
        return accounts.Any(a=>(normalized.Length>0&&BankingRules.NormalizeIban(a.Iban)==normalized)||(person.Length>0&&Name(a.OwnerName)==person));
    }
    internal static string? BicPrefix(string? value)
    {
        var bic=BankingRules.NormalizeIban(value??"");
        return bic.Length>=8&&bic.Take(8).All(char.IsAsciiLetterOrDigit)?bic[..8]:null;
    }

    internal static Account? MatchOtherAccount(Entry entry,IReadOnlyList<Account> accounts,string party)
    {
        if(Mmi.IsDirectDebit(entry))return null;
        string iban=BankingRules.NormalizeIban(entry.CounterpartyIban);
        if(iban.Length>0)return accounts.FirstOrDefault(account=>account.Id!=entry.AccountId&&BankingRules.NormalizeIban(account.Iban)==iban);
        if(BicPrefix(entry.CounterpartyBic) is not {} prefix||!Contains(accounts,party,null))return null;
        var candidates=accounts.Where(account=>account.InstitutionBics?.Contains(prefix)==true).Take(2).ToArray();
        return candidates.Length==1&&candidates[0].Id!=entry.AccountId?candidates[0]:null;
    }

    static readonly Dictionary<string,string> Institutions = new()
    {
        ["NORWNO"]="Bank Norwegian",["REVOLT"]="Revolut",["BUNQNL"]="bunq",["TRWIBE"]="Wise",["KLRNSE"]="Klarna"
    };

    internal static MerchantResolution? ExternalTransfer(Entry entry,IReadOnlyList<Account> accounts,string party)
    {
        if(entry.Amount>=0||Mmi.IsDirectDebit(entry)||!Contains(accounts,party,null))return null;
        string iban=BankingRules.NormalizeIban(entry.CounterpartyIban);
        if(iban.Length>0&&accounts.Any(account=>BankingRules.NormalizeIban(account.Iban)==iban))return null;
        string text=entry.Purpose+" "+entry.AdditionalInformation;
        string? label=RecurringCosts.FinanceMerchantIn(text);
        bool savings=label!=null;
        bool card=new[]{"kreditkarte","credit card","kartenabrechnung","visa","mastercard"}.Any(word=>RecurringCosts.Word(text,word));
        if(iban.Length==0&&!savings&&!card&&Mmi.Kind(entry)!="transfer"&&!RecurringCosts.StandingOrder(entry))return null;
        if(label==null&&BicPrefix(entry.CounterpartyBic) is {} bic)label=Institutions.GetValueOrDefault(bic[..6]);
        label??=BankArtwork.InstitutionName(iban);
        if(label==null&&card)label="Kreditkarte";
        label??=iban.Length>=4?"Konto "+iban[^4..]:"Eigenes Konto";
        return new(label,savings&&!card?"own_external":"own_external_expense",.9);
    }
    internal static Account Learn(Account account,JsonArray transactions){
        if(string.IsNullOrWhiteSpace(account.Iban))return account;
        var names=new Dictionary<string,string>();
        var bics=(account.InstitutionBics??[]).ToHashSet(StringComparer.Ordinal);
        foreach(var transaction in transactions){
            if(!BankAmount.TryParse(transaction?["amount"]?["amount"]?.GetValue<string>(),out var amount)||amount==0)continue;
            var own=transaction?[amount<0?"debtor":"creditor"];
            if(BankingRules.NormalizeIban(own?["iban"]?.GetValue<string>()??"")!=BankingRules.NormalizeIban(account.Iban))continue;
            if(amount<0&&BicPrefix(own?["bic"]?.GetValue<string>()) is {} bic)bics.Add(bic);
            string? name=own?["name"]?.GetValue<string>();string key=Name(name);
            if(key.Length>0)names[key]=name!.Trim();
        }
        return account with
        {
            OwnerName=string.IsNullOrWhiteSpace(account.OwnerName)&&names.Count==1?names.Values.Single():account.OwnerName,
            InstitutionBics=bics.Count==0?null:bics.Order(StringComparer.Ordinal).ToArray()
        };
    }
}
