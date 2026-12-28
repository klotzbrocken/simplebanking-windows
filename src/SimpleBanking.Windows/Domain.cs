using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SimpleBanking;

public sealed record Account(string Id, string Name, string Iban, string Currency, decimal Balance, string? ConnectionId = null, bool BalanceKnown = true, string? LogoId = null, DateTimeOffset? BalanceFetchedAt = null, string? BankName = null,string? OwnerName=null,bool BalanceIsBooked=false,string? GroupId=null,string[]? InstitutionBics=null, DateOnly? HistoryFrom=null, bool CreditIncluded=false);
public sealed record AccountGroup(string Id,string Name,bool Collapsed=false);
public sealed record Entry(string Id, string AccountId, DateOnly Date, decimal Amount, string Currency,
    string Merchant, string Purpose, string Category, bool Pending = false, bool Read = false, bool Flagged = false, string Note = "",
    DateOnly? ValueDate = null, string CounterpartyIban = "", string CounterpartyBic = "", string AdditionalInformation = "", string PurposeCode = "", string? BankCounterpartyName = null, string EndToEndId = "", bool CategoryManual = false,
    List<BookingAttachment>? Attachments = null, DateTime? ReminderAt = null, bool ReminderDone = false, string? OriginalMerchant = null, byte[]? CustomLogo = null, string? MerchantOverride = null, [property: System.Text.Json.Serialization.JsonIgnore] byte[]? MerchantLogo = null,
    string BankTransactionCode = "", string? MerchantSource = null, double? MerchantConfidence = null, TodoLink? ToDo = null,string DateSource="bookingDate",string? BankRecord=null,
    string MandateId="",string CreditorId="",string? UltimateCounterparty=null,DateOnly? RefundExpected=null,bool Suggested=false,[property:System.Text.Json.Serialization.JsonIgnore] bool RoundedDisplay=false,[property:System.Text.Json.Serialization.JsonIgnore] bool FixedDisplay=false,[property:System.Text.Json.Serialization.JsonIgnore] bool SavingsDisplay=false,string? AppliedRule=null,string? MerchantIdentity=null);
public sealed record BookingAttachment(string Id,string Name,byte[] Content);
public sealed record TransferDraft(string AccountId, string Name, string Iban, decimal Amount, string Purpose, DateOnly? Date = null, string? RoundupId = null,bool InstantOnly=false,bool StandardOnly=false);
public sealed class BankData
{
    internal BankData CopyForRemoval()=>(BankData)MemberwiseClone();
    public Dictionary<string,DirectDebitState> DirectDebitStates { get; set; } = new();
    public bool DirectDebitWatchEnabled { get; set; } = true;
    public DateTimeOffset? DirectDebitVigilantUntil { get; set; }
    public HashSet<string> ReviewedDirectDebitCreditors { get; set; } = [];
    public TodoConnection ToDo {get;set;}=new();
    public List<AutomationClient> AutomationClients {get;set;}=[];
    public List<AutomationDraft> AutomationDrafts {get;set;}=[];
    public AiConfiguration Ai {get;set;}=new();
    public Dictionary<string,DateOnly> AttentionReadUntil {get;set;} = new();
    public Dictionary<string,byte[]> MerchantLogos {get;set;} = new();
    public List<MerchantUserRule> MerchantRules {get;set;} = [];
    public Dictionary<string,string> CategoryNames {get;set;} = new();
    public Dictionary<string,string> CategoryColors {get;set;} = new();
    public Dictionary<string,string> CategorySymbols {get;set;} = new();
    public HashSet<string> ArchivedCategories {get;set;} = [];
    public Dictionary<string,List<TanMethod>> OfferedTanMethods {get;set;} = new();
    public Dictionary<string,TanMethod> PreferredTanMethods {get;set;} = new();
    public Dictionary<string,StandingOrdersSnapshot> StandingOrders {get;set;} = new();
    public string? SimpleSendLicense {get;set;}
    public List<PaymentRecord> Payments {get;set;} = [];
    public List<PaymentTemplate> PaymentTemplates {get;set;} = [];
    public List<Entry> UnmatchedEnrichments {get;set;} = [];
    public List<RoundupResolution> Roundups {get;set;} = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public List<AssignmentRule> Rules { get; set; } = [];
    readonly List<JsonElement> unreadableRules=[];
    [System.Text.Json.Serialization.JsonPropertyName("Rules")]
    public JsonElement[] StoredRules
    {
        get=>Rules.Select(rule=>JsonSerializer.SerializeToElement(rule)).Concat(unreadableRules).ToArray();
        set
        {
            Rules.Clear();
            unreadableRules.Clear();
            foreach(var raw in value??[])
            {
                try
                {
                    if(raw.Deserialize<AssignmentRule>() is {Id.Length:>0,Conditions:not null} rule &&
                       rule.Conditions.All(c=>c?.Operator!=null&&c.Value!=null&&
                           c.Field is "Händler" or "Empfänger" or "Absender" or "Zweck" or "Volltext" or "E2E-ID" or "Betrag" or "Buchungsart" or "Intervall"))
                    {
                        Rules.Add(rule);
                        continue;
                    }
                }
                catch(JsonException) { }
                // Preserve newer formats verbatim without executing a partial condition.
                unreadableRules.Add(raw.Clone());
            }
        }
    }
    public Dictionary<string,string> RecurringAssignments { get; set; } = new();
    public int Version { get; set; } = 1;
    public List<Account> Accounts { get; set; } = [];
    public List<AccountGroup> AccountGroups { get; set; } = [];
    public Dictionary<string,DateTimeOffset> StandingOrderAttempts {get;set;}=[];
    public Dictionary<string,string> LearnedNames {get;set;}=[];
    public DateOnly? LastImportantNotice {get;set;}
    public HashSet<string> NotifiedKeys {get;set;}=[];
    public Dictionary<string,string> LearnedCategories {get;set;}=[];
    public Dictionary<string,string> SuggestedCategories {get;set;}=[];
    public HashSet<string> SkippedMerchants {get;set;}=[];
    public List<Entry> Entries { get; set; } = [];
    public List<TransferDraft> Drafts { get; set; } = [];
    public YaxiSettings? Yaxi { get; set; }
    public List<BankConnection> Connections { get; set; } = [];
}
public static class BankingRules
{
    public static string NormalizeIban(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
    public static bool ValidIban(string value)
    {
        var s = NormalizeIban(value);
        if (!Regex.IsMatch(s, "^[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}$")) return false;
        if (s.StartsWith("DE") && s.Length != 22) return false;
        int rem = 0;
        foreach (var c in s[4..] + s[..4])
            foreach (var d in c is >= 'A' and <= 'Z' ? (c - 'A' + 10).ToString(CultureInfo.InvariantCulture) : c.ToString())
                rem = (rem * 10 + d - '0') % 97;
        return rem == 1;
    }
    public static bool WordMatch(string haystack, string needle, bool prefix = false)
    {
        if (needle.Length == 0) return false;
        var pattern = (char.IsLetter(needle[0]) ? @"(?<!\p{L})" : "") + Regex.Escape(needle)
            + (!prefix && char.IsLetter(needle[^1]) ? @"(?!\p{L})" : "");
        return Regex.IsMatch(haystack, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }
    public static string? Validate(TransferDraft t)
    {
        if (string.IsNullOrWhiteSpace(t.AccountId)) return "Quellkonto fehlt.";
        if (string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 70) return "Empfängername muss 1–70 Zeichen enthalten.";
        if (!ValidIban(t.Iban)) return "IBAN ist ungültig.";
        if (t.Amount <= 0 || decimal.Round(t.Amount, 2) != t.Amount) return "Betrag muss positiv sein und höchstens zwei Nachkommastellen haben.";
        if(t.Amount>100000)return "Betrag zu hoch (max. 100.000 €).";
        if (t.Purpose.Length > 140) return "Verwendungszweck darf höchstens 140 Zeichen enthalten.";
        if (t.Date < DateOnly.FromDateTime(DateTime.Today)) return "Ausführungstag liegt in der Vergangenheit.";
        if(t.StandardOnly&&t.InstantOnly)return "Widersprüchliche Ausführungsart.";
        if(t.Date!=null&&t.InstantOnly)return "Echtzeit kann nicht mit einem Ausführungstermin kombiniert werden.";
        return null;
    }
    public static TransferDraft? ParseGiroCode(string value, string accountId)
    {
        var lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(s => s.Trim()).ToArray();
        if (lines.Length < 7 || lines[0] != "BCD" || lines[3] != "SCT" || !ValidIban(lines[6])) return null;
        decimal amount = 0;
        if (lines.Length > 7 && lines[7].StartsWith("EUR"))
            decimal.TryParse(lines[7][3..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
        var purpose = lines.Length > 10 && lines[10].Length > 0 ? lines[10] : lines.Length > 9 ? lines[9] : "";
        return new(accountId, lines[5], NormalizeIban(lines[6]), amount, purpose);
    }
    public static string Money(decimal amount, string currency) => amount.ToString("N2", CultureInfo.GetCultureInfo("de-DE")) + " " + currency;
    public static Dictionary<string, decimal> Totals(IEnumerable<Entry> entries) => entries.GroupBy(e => e.Currency).ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));
}

// Independently encrypted data roots for demo and real use. Product API keys are build resources.
public sealed class EncryptedStore(string root)
{
    // Omit only optional Entry constructor defaults. Older readers reconstruct the same
    // defaults; required fields and non-default enrichment values stay in the v1 format.
    static readonly JsonSerializerOptions CompactJson=CreateCompactJson();
    static JsonSerializerOptions CreateCompactJson(){
        var resolver=new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver();
        var defaults=typeof(Entry).GetConstructors().Single().GetParameters().Where(p=>p.HasDefaultValue).ToDictionary(p=>p.Name!,p=>p.DefaultValue,StringComparer.OrdinalIgnoreCase);
        resolver.Modifiers.Add(type=>{if(type.Type==typeof(Entry))foreach(var property in type.Properties)if(defaults.TryGetValue(property.Name,out var value))property.ShouldSerialize=(_,actual)=>!Equals(actual,value);});
        return new(){TypeInfoResolver=resolver,DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull};
    }
    private const int Iterations = 600_000;
    private static readonly byte[] Aad = "simplebanking-windows-v1"u8.ToArray();
    public string Root { get; } = Path.GetFullPath(root);
    public string FilePath => Path.Combine(Root, "vault.sbw");
    public bool Exists => File.Exists(FilePath);
    internal void ClearInternalCopies()
    {
        if(!Directory.Exists(Root))return;
        foreach(var path in Directory.EnumerateFiles(Root,"vault.sbw.*",SearchOption.TopDirectoryOnly))
        {
            // Only names generated by this store. User-selected exports stay untouched.
            if(Regex.IsMatch(Path.GetFileName(path),@"^vault\.sbw\.(previous|tmp|[a-f0-9]{32}\.tmp|reset-\d{8}-\d{6}-[a-f0-9]{32})$"))
                File.Delete(path);
        }
    }

    internal void Reset()
    {
        ClearInternalCopies();
        File.Delete(FilePath);
    }
    private sealed record Envelope(int Version, int Iterations, byte[] Salt, byte[] Nonce, byte[] Tag, byte[] Ciphertext);
    public static byte[] Encrypt(BankData data, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = JsonSerializer.SerializeToUtf8Bytes(data,CompactJson);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        var cipher = new byte[plain.Length]; var tag = new byte[16];
        try { using var aes = new AesGcm(key, 16); aes.Encrypt(nonce, plain, cipher, tag, Aad); }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, Iterations, salt, nonce, tag, cipher));
        if(bytes.Length>64*1024*1024)throw new InvalidDataException("Die verschlüsselte Sicherung überschreitet 64 MB. Es wurden keine Daten ausgelassen.");
        return bytes;
    }
    public static BankData Decrypt(byte[] bytes, string password)
    {
        if (bytes.Length > 64 * 1024 * 1024) throw new InvalidDataException("Sicherung zu groß.");
        var e = JsonSerializer.Deserialize<Envelope>(bytes) ?? throw new InvalidDataException("Leere Sicherung.");
        if (e.Version != 1 || e.Iterations != Iterations || e.Salt.Length != 16 || e.Nonce.Length != 12 || e.Tag.Length != 16)
            throw new InvalidDataException("Nicht unterstütztes Sicherungsformat.");
        var key = Rfc2898DeriveBytes.Pbkdf2(password, e.Salt, e.Iterations, HashAlgorithmName.SHA256, 32);
        var plain = new byte[e.Ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, 16); aes.Decrypt(e.Nonce, e.Ciphertext, e.Tag, plain, Aad);
            var data = JsonSerializer.Deserialize<BankData>(plain) ?? throw new InvalidDataException("Leere Daten.");
            if (data.Version != 1 || data.Accounts.Select(a => a.Id).Distinct().Count() != data.Accounts.Count
                || !data.Entries.Select(t=>(t.AccountId,t.Currency)).ToHashSet().IsSubsetOf(data.Accounts.Select(a=>(a.Id,a.Currency))))
                throw new InvalidDataException("Inkonsistente Kontodaten.");
            return data;
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }
    public BankData Load(string password) => Decrypt(File.ReadAllBytes(FilePath), password);
    public static void WriteBackup(string path,BankData data,string password) {
        var bytes=Encrypt(data,password);
        var full=Path.GetFullPath(path);var temporary=full+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(bytes);stream.Flush(true);}
            File.Move(temporary,full,true);
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    public void Save(BankData data, string password)
    {
        Directory.CreateDirectory(Root);
        var bytes = Encrypt(data, password);
        if(bytes.Length>64*1024*1024)throw new InvalidDataException("Der Tresor überschreitet 64 MB. Bitte Anhänge exportieren und entfernen.");
        var temporary = FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            if (File.Exists(FilePath)) File.Replace(temporary, FilePath, FilePath + ".previous");
            else File.Move(temporary, FilePath);
        }
        finally { File.Delete(temporary); }
    }
}

public static class DemoData
{
    // No routable bank code or complete account numbers in repository fixtures.
    internal static string Iban(int serial)
    {
        if(serial<1)throw new ArgumentOutOfRangeException(nameof(serial));
        string body=serial.ToString("D18",CultureInfo.InvariantCulture);
        int remainder=0;
        foreach(char digit in body+"131400")remainder=(remainder*10+digit-'0')%97;
        return "DE"+(98-remainder).ToString("D2",CultureInfo.InvariantCulture)+body;
    }
    internal static string GroupedIban(int serial)=>string.Join(" ",Iban(serial).Chunk(4).Select(chars=>new string(chars)));

    public static BankData Create()
    {
        var d = new BankData();
        d.Accounts.Add(new("demo-current", "Girokonto · Demo", DemoData.Iban(1), "EUR", 3284.52m, LogoId: "commerz", BankName: "Commerzbank",BalanceIsBooked:true));
        d.Accounts.Add(new("demo-savings", "Tagesgeld · Demo", DemoData.Iban(2), "EUR", 12500m, LogoId: "ing", BankName: "ING"));
        var merchants = new[] { ("REWE", "Lebensmittel", -54.29m), ("Deutsche Bahn", "Mobilität", -49m), ("Stadtwerke", "Wohnen", -92m), ("Buchhandlung", "Freizeit", -24.90m), ("Arbeitgeber", "Gehalt", 2850m), ("Vermietung", "Wohnen", -850m) };
        var today=DateOnly.FromDateTime(DateTime.Today);
        var rentDate=new DateOnly(today.Year,today.Month,5);
        if(rentDate>today)rentDate=rentDate.AddMonths(-1);
        string demoRentIban=DemoData.Iban(3);
        var salaryMonth=new DateOnly(today.Year,today.Month,1);
        if(BankCalendar.OpenDay(salaryMonth.AddDays(24),-1)>today)salaryMonth=salaryMonth.AddMonths(-1);
        for (int month = 0; month < 12; month++)
            for (int i = 0; i < merchants.Length; i++)
            {
                var m = merchants[i]; bool rent=m.Item1=="Vermietung";
                var date=rent?rentDate.AddMonths(-month):m.Item2=="Gehalt"?BankCalendar.OpenDay(salaryMonth.AddMonths(-month).AddDays(24),-1):today.AddMonths(-month).AddDays(-i);
                d.Entries.Add(new($"demo-{month}-{i}", "demo-current", date, m.Item3, "EUR", m.Item1, m.Item2=="Gehalt"?"Gehalt · synthetische Beispielbuchung":"Synthetische Beispielbuchung", m.Item2,
                    CounterpartyIban:rent?demoRentIban:""));
            }
        d.StandingOrders["demo-current"]=new(DateTimeOffset.Now,
            [new("Vermietung · Demo",850m,"EUR",rentDate.AddMonths(-12),null,null,1,[],rentDate.Day,
                "Synthetischer Dauerauftrag","Following",demoRentIban)]);
        var directDebitServices=new[]{
            (Name:"Netflix", Amount:13.99m, Category:"Abos & Digital", Day:5, Creditor:"DE98ZZZ00000000001"),
            (Name:"Spotify", Amount:10.99m, Category:"Abos & Digital", Day:8, Creditor:"DE98ZZZ00000000002"),
            (Name:"Allianz", Amount:72.30m, Category:"Versicherungen", Day:12, Creditor:"DE98ZZZ00000000003"),
            (Name:"Telekom", Amount:39.95m, Category:"Abos & Digital", Day:15, Creditor:"DE98ZZZ00000000004")
        };
        for(int month=0;month<12;month++){
            var anchor=new DateOnly(today.Year,today.Month,1).AddMonths(-month);
            foreach(var service in directDebitServices)
            {
                var date=anchor.AddDays(service.Day-1);
                if(date>today)continue;
                d.Entries.Add(new($"demo-sub-{month}-{service.Name}","demo-current",date,-service.Amount,
                    "EUR",service.Name,"Monatliches Abonnement · synthetische Daten",service.Category,
                    AdditionalInformation:"SEPA LASTSCHRIFT",PurposeCode:"DBIT",
                    MandateId:"DEMO-"+service.Name,CreditorId:service.Creditor));
            }
            if(anchor.AddDays(1)<=today)d.Entries.Add(new($"demo-interest-{month}","demo-savings",anchor.AddDays(1),23.42m,"EUR","ING","Zinsgutschrift · synthetische Daten","Einkommen"));
        }
        for(int day=1;day<=180;day+=3)
        {
            var amount=-(7.25m+day*13%35);
            d.Entries.Add(new("demo-shopping-"+day,"demo-current",today.AddDays(-day),amount,"EUR",day%2==0?"Wochenmarkt":"Bäckerei","Synthetischer Einkauf","Essen & Alltag"));
        }
        // Model paired transfers to the demo savings account. Both legs are
        // visible individually and net to zero when all accounts are selected.
        for(int month=0;month<12;month++)
        {
            var payday=BankCalendar.OpenDay(salaryMonth.AddMonths(-month).AddDays(24),-1);
            decimal transfer=1000m;
            d.Entries.Add(new("demo-household-"+month,"demo-current",payday,-400m,"EUR","Haushaltskasse · Demo","Haushalt · synthetische Beispielbuchung","Essen & Alltag"));
            d.Entries.Add(new("demo-save-out-"+month,"demo-current",payday,-transfer,"EUR","Tagesgeld · Demo","Übertrag auf eigenes Konto","Sparen",
                CounterpartyIban:d.Accounts[1].Iban,MerchantSource:"own_account"));
            d.Entries.Add(new("demo-save-in-"+month,"demo-savings",payday,transfer,"EUR","Girokonto · Demo","Übertrag vom eigenen Konto","Umbuchung",
                CounterpartyIban:d.Accounts[0].Iban,MerchantSource:"own_account"));
        }
        d.Entries.Add(new("demo-pending","demo-current",today,-42.80m,"EUR","REWE","Vorgemerkter Einkauf · synthetische Daten","Essen & Alltag",Pending:true));
        d.Entries.Add(new("demo-reminder","demo-current",today.AddDays(-2),-89m,"EUR","Fahrradwerkstatt","Reparatur · synthetische Daten","Mobilität",Note:"Beleg für die Garantie prüfen",ReminderAt:DateTime.Today.AddHours(9)));
        d.Rules.Add(new("demo-rule",true,10,[new("Händler","enthält","Netflix")],"Abos & Digital","Abos"));
        var demoTransfer=new TransferDraft("demo-current","Max Muster",DemoData.Iban(1),25m,"Gemeinsames Essen · Demo");
        d.PaymentTemplates.Add(new("demo-template","Gemeinsames Essen",demoTransfer,true));
        d.Payments.Add(new("SBDEMO000000000000000000000000001",demoTransfer,DateTimeOffset.Now.AddDays(-2),"Bankannahme simuliert",true));
        using(var receipt=new Bitmap(360,180)){using(var g=Graphics.FromImage(receipt)){g.Clear(Color.White);using var font=new Font("Arial",18);g.DrawString("DEMO-BELEG\nFahrradwerkstatt\nReparatur 89,00 EUR\nKeine echte Rechnung",font,Brushes.Black,12,12);}using var stream=new MemoryStream();receipt.Save(stream,System.Drawing.Imaging.ImageFormat.Png);int i=d.Entries.FindIndex(e=>e.Id=="demo-reminder");d.Entries[i]=d.Entries[i] with{Attachments=[new("demo-attachment","Demo-Beleg.png",stream.ToArray())]};}
        return d;
    }
}
