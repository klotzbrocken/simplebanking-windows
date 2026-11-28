using System.Globalization;

namespace SimpleBanking;

internal static class BankAmount
{
    internal static bool TryParse(string? value,out decimal result)
    {
        string text=string.Concat((value??"").Where(c=>!char.IsWhiteSpace(c)));
        int comma=text.LastIndexOf(','), dot=text.LastIndexOf('.');
        if(comma>=0&&comma>dot)text=text.Replace(".","").Replace(',','.');
        else if(comma>=0)text=text.Replace(",","");
        return decimal.TryParse(text,NumberStyles.AllowLeadingSign|NumberStyles.AllowTrailingSign|NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,out result);
    }

    internal static decimal Parse(string? value)=>TryParse(value,out var result)?result:
        throw new InvalidDataException("Die Bankantwort enthält einen ungültigen Betrag.");
}
