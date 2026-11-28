using System.Text.Json.Nodes;

namespace SimpleBanking;

public sealed record TanMethod(string Key,string Label);

internal static class TanMethods
{
    internal static List<TanMethod> Offered(JsonObject result)
    {
        // DialogContext::Sca in the native SDK. Account and VoP prompts are separate contexts.
        if(result["kind"]?.GetValue<string>()!="dialog" || result["dialogContext"]?.GetValue<int>()!=0 ||
            result["input"]?["kind"]?.GetValue<string>()!="selection" ||
            result["input"]?["options"] is not JsonArray options)return [];
        return options.Select(option=>new TanMethod(option!["key"]!.GetValue<string>(),option["label"]!.GetValue<string>())).ToList();
    }

    internal static int SelectedIndex(List<TanMethod> offered,TanMethod? preferred)
    {
        if(preferred==null)return -1;
        int exact=offered.IndexOf(preferred);
        if(exact>=0)return exact;
        var labels=offered.Select((method,index)=>(method,index))
            .Where(item=>item.method.Label.Equals(preferred.Label,StringComparison.OrdinalIgnoreCase)).ToArray();
        return labels.Length==1?labels[0].index:-1;
    }
}

internal sealed partial class MainWindow
{
    Task<BankReply> PromptBankApproval(BankConnection connection,YaxiClient client,string ticket,LoopbackCallback callback,
        JsonObject result,CancellationToken cancellation)
    {
        var offered=TanMethods.Offered(result);
        if(offered.Count>0 &&
            (!data.OfferedTanMethods.TryGetValue(connection.Id,out var previous)||!previous.SequenceEqual(offered)))
        {
            data.OfferedTanMethods[connection.Id]=offered;
        }
        return BankDialogs.Prompt(this,client,ticket,callback,result,cancellation,
            TanMethods.SelectedIndex(offered,data.PreferredTanMethods.GetValueOrDefault(connection.Id)));
    }

    internal void AddTanSettings(Control parent)
    {
        foreach(var connection in data.Connections)
        {
            if(!data.OfferedTanMethods.TryGetValue(connection.Id,out var offered)||offered.Count==0)continue;
            parent.Controls.Add(DashboardWindow.Label("TAN-Verfahren · "+connection.Name));
            var picker=new ComboBox {Width=280,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="TAN-Verfahren für "+connection.Name};
            picker.Items.Add("Bei der Freigabe wählen");
            picker.Items.AddRange(offered.Select(method=>method.Label).ToArray());
            picker.SelectedIndex=TanMethods.SelectedIndex(offered,data.PreferredTanMethods.GetValueOrDefault(connection.Id))+1;
            picker.SelectionChangeCommitted+=(_,_) =>
            {
                if(!Unlocked||bankBusy)return;
                var previous=data.PreferredTanMethods;
                data.PreferredTanMethods=new(previous);
                if(picker.SelectedIndex==0)data.PreferredTanMethods.Remove(connection.Id);
                else data.PreferredTanMethods[connection.Id]=offered[picker.SelectedIndex-1];
                try{Save();}
                catch{data.PreferredTanMethods=previous;throw;}
            };
            parent.Controls.Add(picker);
        }
    }
}
