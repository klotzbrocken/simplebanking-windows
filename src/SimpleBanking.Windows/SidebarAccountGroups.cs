namespace SimpleBanking;

internal static class SidebarAccountGroups
{
    internal static List<Account> Move(IEnumerable<Account> accounts,string id,string? group,string? before=null)
    {
        var result=accounts.ToList();
        var account=result.Find(item=>item.Id==id);
        if(account==null||before==id)return result;
        result.Remove(account);
        int index=result.FindIndex(item=>item.Id==before&&item.GroupId==group);
        result.Insert(index<0?result.Count:index,account with{GroupId=group});
        return result;
    }
}

internal sealed partial class MainWindow
{
    const string AccountDragFormat="simplebanking.account";

    void CommitGroups(List<Account> accounts,List<AccountGroup> groups)
    {
        if(!Unlocked||bankBusy)return;
        var previousAccounts=data.Accounts;
        var previousGroups=data.AccountGroups;
        data.Accounts=accounts;
        data.AccountGroups=groups;
        try {Save();}
        catch {data.Accounts=previousAccounts;data.AccountGroups=previousGroups;throw;}
        Populate();
    }

    void MoveSidebarAccount(string accountId,string? groupId,string? before=null) =>
        CommitGroups(SidebarAccountGroups.Move(data.Accounts,accountId,groupId,before),data.AccountGroups);

    void AcceptAccountDrop(Control control,string? groupId,string? before=null)
    {
        control.AllowDrop=true;
        control.DragEnter+=(_,args)=>args.Effect=args.Data?.GetDataPresent(AccountDragFormat)==true?DragDropEffects.Move:DragDropEffects.None;
        control.DragDrop+=(_,args)=>
        {
            if(args.Data?.GetData(AccountDragFormat) is string id)MoveSidebarAccount(id,groupId,before);
        };
    }

    void SetupAccountActions(Button button,Account account)
    {
        var menu=new ContextMenuStrip();
        menu.Items.Add("Neue Gruppe mit diesem Konto …",null,(_,_) =>
        {
            string? name=GroupName();
            if(name==null)return;
            var group=new AccountGroup(Guid.NewGuid().ToString("N"),name);
            CommitGroups(SidebarAccountGroups.Move(data.Accounts,account.Id,group.Id),[..data.AccountGroups,group]);
        });
        foreach(var group in data.AccountGroups.Where(group=>group.Id!=account.GroupId))
            menu.Items.Add("In „"+group.Name+"“ verschieben",null,(_,_)=>MoveSidebarAccount(account.Id,group.Id));
        if(account.GroupId!=null)menu.Items.Add("Aus Gruppe entfernen",null,(_,_)=>MoveSidebarAccount(account.Id,null));
        button.ContextMenuStrip=menu;
        button.Disposed+=(_,_)=>menu.Dispose();
        AcceptAccountDrop(button,account.GroupId,account.Id);
        Point? pressed=null;
        button.MouseDown+=(_,args)=>{if(args.Button==MouseButtons.Left)pressed=args.Location;};
        button.MouseUp+=(_,_)=>pressed=null;
        button.MouseMove+=(_,args)=>
        {
            if(args.Button!=MouseButtons.Left||pressed is not {} point||
                (Math.Abs(args.X-point.X)<SystemInformation.DragSize.Width&&Math.Abs(args.Y-point.Y)<SystemInformation.DragSize.Height))return;
            pressed=null;
            button.DoDragDrop(new DataObject(AccountDragFormat,account.Id),DragDropEffects.Move);
        };
    }

    string? GroupName(AccountGroup? group=null)
    {
        int epoch=Volatile.Read(ref securityEpoch);
        string? name=Prompt("Kontogruppe","Name der Gruppe",value:group?.Name??"")?.Trim();
        if(!Unlocked||epoch!=Volatile.Read(ref securityEpoch)||name==null)return null;
        if(name.Length is <1 or >40||data.AccountGroups.Any(item=>item.Id!=group?.Id&&item.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this,"Bitte einen eindeutigen Gruppennamen mit 1 bis 40 Zeichen eingeben.");
            return null;
        }
        return name;
    }

    void SetupGroupActions(Button button,AccountGroup group)
    {
        var menu=new ContextMenuStrip();
        menu.Items.Add("Gruppe umbenennen …",null,(_,_) =>
        {
            if(GroupName(group) is {} name)CommitGroups(data.Accounts,data.AccountGroups.Select(item=>item.Id==group.Id?item with{Name=name}:item).ToList());
        });
        menu.Items.Add("Gruppe auflösen",null,(_,_)=>CommitGroups(
            data.Accounts.Select(item=>item.GroupId==group.Id?item with{GroupId=null}:item).ToList(),
            data.AccountGroups.Where(item=>item.Id!=group.Id).ToList()));
        button.ContextMenuStrip=menu;
        button.Disposed+=(_,_)=>menu.Dispose();
        AcceptAccountDrop(button,group.Id);
    }
}
