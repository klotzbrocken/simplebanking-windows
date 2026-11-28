using System.Globalization;
using Microsoft.VisualBasic.FileIO;
using System.Text;

namespace SimpleBanking;

internal static class BankCsvImport
{
    internal static string Read(string path)
    {
        try {return File.ReadAllText(path,new UTF8Encoding(false,true));}
        catch(DecoderFallbackException)
        {
            return File.ReadAllText(path,CodePagesEncodingProvider.Instance.GetEncoding(1252)!);
        }
    }

    internal static List<Entry> Parse(string text,Account account)=>Parse(text,account,out _);

    internal static List<Entry> Parse(string text,Account account,out bool verifiedAccount)
    {
        verifiedAccount=false;
        static TextFieldParser Reader(string input,string separator)
        {
            var parser=new TextFieldParser(new StringReader(input)){HasFieldsEnclosedInQuotes=true};
            parser.SetDelimiters(separator);
            return parser;
        }
        static string Header(string value)=>AssignmentRules.Normalize(value.TrimStart('\uFEFF'))
            .Replace("ae","a",StringComparison.Ordinal).Replace("oe","o",StringComparison.Ordinal)
            .Replace("ue","u",StringComparison.Ordinal);
        var result=new List<Entry>();
        bool recognized=false;
        foreach(string separator in new[]{";",","})
        {
            using var parser=Reader(text,separator);
            string[] columns;
            try { columns=parser.ReadFields()?.Select(Header).ToArray()??[]; }
            catch(MalformedLineException){continue;}
            int date=Array.FindIndex(columns,h=>h is "buchungstag" or "buchungsdatum" or "date");
            int amount=Array.FindIndex(columns,h=>h is "betrag" or "amount");
            if(date<0||amount<0||!columns.Any(h=>h is "auftragskonto" or "iban kontoinhaber" or "kontonummer" or "zahlungsempfanger" or "account"))continue;
            recognized=true;
            while(!parser.EndOfData)
            {
                var row=parser.ReadFields()??[];
                string Value(params string[] labels)
                {
                    foreach(var label in labels)
                    {
                        int index=Array.IndexOf(columns,label);
                        if(index>=0&&index<row.Length&&!string.IsNullOrWhiteSpace(row[index]))return row[index].Trim();
                    }
                    return "";
                }
                if(row.Length<=Math.Max(date,amount)||!DateOnly.TryParseExact(row[date].Trim(),
                    ["dd.MM.yyyy","dd.MM.yy","yyyy-MM-dd","d.M.yyyy"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var booked))continue;
                string own=Value("auftragskonto","iban kontoinhaber","account");
                if(own.Length==0&&columns.Contains("buchungsdatum"))own=Value("kontonummer");
                own=BankingRules.NormalizeIban(own);
                string expected=BankingRules.NormalizeIban(account.Iban);
                if(own.Length>0&&own!=expected&&!(own.Length>=6&&own.All(char.IsAsciiDigit)&&expected.EndsWith(own,StringComparison.Ordinal)))
                    throw new InvalidDataException("Die CSV-Datei enthält Buchungen eines anderen Kontos.");
                verifiedAccount|=own.Length>0;
                string currency=Value("wahrung","currency").ToUpperInvariant();
                if(currency.Length==0)currency="EUR";
                if(currency!=account.Currency)throw new InvalidDataException("Die Währung der CSV-Datei stimmt nicht mit dem Konto überein.");
                if(!BankAmount.TryParse(row[amount],out var value))throw new InvalidDataException("Ungültiger Betrag in der CSV-Datei.");
                string name=Value("begunstigter/zahlungspflichtiger","zahlungsempfanger",value<0?"empfanger":"sender","name");
                string type=Value("transaktionstyp","umsatzart","buchungstext");
                string purpose=Value("verwendungszweck","beschreibung","description");
                string valueDate=Value("valutadatum","wertstellung","interest date");
                DateOnly? valuta=DateOnly.TryParseExact(valueDate,["dd.MM.yyyy","dd.MM.yy","yyyy-MM-dd","d.M.yyyy"],
                    CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsedDate)?parsedDate:null;
                result.Add(new("",account.Id,booked,value,currency,name,purpose,"Unkategorisiert",ValueDate:valuta,
                    CounterpartyIban:Value("kontonummer/iban","iban","counterparty",columns.Contains("blz")?"kontonummer":""),
                    CounterpartyBic:Value("bic","bic (swift-code)"),AdditionalInformation:type,BankCounterpartyName:name,
                    EndToEndId:Value("kundenreferenz (end-to-end)"),MandateId:Value("mandatsreferenz"),CreditorId:Value("glaubiger id")));
            }
            break;
        }
        if(!recognized||result.Count==0)throw new InvalidDataException("Keine Buchungen in einem unterstützten Bank-CSV-Format gefunden.");
        return StatementImport.Identify(result);
    }
}
