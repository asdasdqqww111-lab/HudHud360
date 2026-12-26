using HudHud360.Engines.Actions;
using HudHud360.Engines.Blocks;
using HudHud360.Engines.Files;
using HudHud360.Engines.Notifications;
using HudHud360.Engines.Records;
using HudHud360.Engines.Rules;
using HudHud360.Engines.Runtime;
using HudHud360.Engines.Search;
using HudHud360.Engines.Tasks;
using HudHud360.Engines.Transactions;
using HudHud360.Engines.Versioning;
using HudHud360.Engines.Workflow;
using HudHud360.Security;
using Microsoft.Extensions.Logging;

namespace HudHud360.Engines;

/// <summary>Strongly typed, system-local service bus. Factories are admitted in dependency order;
/// callers cannot select a different database by providing an id or a path.</summary>
public sealed class SystemServices : IDisposable
{
    public HudHudCoreEngine Engine { get; }
    public System.SystemContext Context { get; }
    public System.AuditService Audit => Engine.Service<System.AuditService>("audit");
    public Security.UserService Users => Engine.Service<Security.UserService>("users");
    public NotificationService Notifications => Engine.Service<NotificationService>("notifications");
    public RulesEngine Rules => Engine.Service<RulesEngine>("rules");
    public RecordService Records => Engine.Service<RecordService>("records");
    public AttachmentService Attachments => Engine.Service<AttachmentService>("files");
    public TaskService Tasks => Engine.Service<TaskService>("tasks");
    public ActionEngine Actions => Engine.Service<ActionEngine>("actions");
    public WorkflowEngine Workflows => Engine.Service<WorkflowEngine>("workflows");
    public Operations.ComplexOperationsEngine Operations => Engine.Service<Operations.ComplexOperationsEngine>("operations");
    public BlockEngine Blocks => Engine.Service<BlockEngine>("blocks");
    public SearchService Search => Engine.Service<SearchService>("search");
    public VersionService Versions => Engine.Service<VersionService>("versions");
    public Documents.OfficeService Office => Engine.Service<Documents.OfficeService>("office");
    public QueryService Queries => Engine.Service<QueryService>("queries");
    public TransactionEngine Transactions => Engine.Service<TransactionEngine>("transactions");
    public Inventory.InventoryService Inventory => Engine.Service<Inventory.InventoryService>("inventory");
    public Warehouse.WarehouseEngine Warehouse => Engine.Service<Warehouse.WarehouseEngine>("warehouse");
    public SystemDiagnostics Diagnostics => Engine.Service<SystemDiagnostics>("diagnostics");
    public IExportService? Exporter { get; set; }
    public Plugins.IPluginInvoker? PluginInvoker { get; set; }
    private readonly RecordService _records;
    public SystemServices(System.SystemContext context, IExportService? exporter = null, Func<IEnumerable<Domain.Logic.BlockDefinition>>? blockLibrary = null)
    {
        Context=context; Exporter=exporter;
        Engine=new(context.Info.SystemId,context.Logger);
        context.Engine=Engine;
        Engine.Add("database",()=>context);
        Engine.Add("design",()=>context.Schema,"database");
        Engine.Add("audit",()=>new System.AuditService(context),"database");
        Engine.Add("users",()=>new Security.UserService(context,Audit),"audit");
        Engine.Add("notifications",()=>new NotificationService(context),"database");
        Engine.Add("rules",()=>new RulesEngine(context),"design");
        Engine.Add("operations",()=>new Operations.ComplexOperationsEngine(this),"users","design");
        Engine.Add("records",()=>new RecordService(context,Rules,Audit,Notifications,Operations),"rules","audit","notifications","operations");
        Engine.Add("files",()=>new AttachmentService(context,Audit,Notifications),"audit","notifications");
        Engine.Add("tasks",()=>new TaskService(context,Audit,Notifications,Users),"users","notifications");
        Engine.Add("transactions",()=>new TransactionEngine(context,Records,Rules,Audit,Notifications),"records");
        Engine.Add("queries",()=>new QueryService(context,Audit,Operations,Records),"records");
        Engine.Add("actions",()=>new ActionEngine(this),"tasks","transactions","files");
        Engine.Add("blocks",()=>new BlockEngine(this,blockLibrary),"actions");
        Engine.Add("workflows",()=>new WorkflowEngine(this),"actions","blocks");
        Engine.Add("search",()=>new SearchService(this),"queries","files","tasks");
        Engine.Add("versions",()=>new VersionService(context,Audit),"design","audit");
        Engine.Add("office",()=>new Documents.OfficeService(context,Audit),"audit");
        Engine.Add("inventory",()=>new Inventory.InventoryService(this),"transactions");
        Engine.Add("warehouse",()=>new Warehouse.WarehouseEngine(this),"transactions");
        Engine.Add("diagnostics",()=>new SystemDiagnostics(this),"design");
        Engine.Start();
        _records=Records;
        _records.Transactions=Transactions;
        var inventoryGuard=new Inventory.InventoryGuard(Inventory);
        _records.Guards.Add(inventoryGuard);
        _records.ReadScopes.Add(inventoryGuard);
        _records.Guards.Add(new Warehouse.WarehouseGuard(context));
        _records.Guards.Add(new Inventory.DerivedStockGuard(context));
        _records.RuleActionsRequested+=OnRuleActions;
    }

    private void OnRuleActions(RuleActionsEvent e)
    {
        foreach (var seq in e.Actions) _=RunRule(seq,e);
    }
    private async Task RunRule(List<Domain.Logic.ActionStep> steps,RuleActionsEvent e)
    {
        try
        {
            using var scope=Engine.Enter("rules",e.Session);
            var ctx=new ActionContext { Session=e.Session,Table=e.Table,RecordId=e.Id,Record=new(e.Record,StringComparer.OrdinalIgnoreCase),Source="قاعدة" };
            var result=await Actions.ExecuteAsync(steps,ctx).ConfigureAwait(false);
            if(!result.Success)Notifications.Send(NotificationCategories.Automation,"فشل إجراء قاعدة",result.Error,tableId:e.Table.Id,recordId:e.Id);
        }
        catch(Exception ex){Context.Logger.LogError(ex,"فشل تنفيذ إجراءات القاعدة على {Table}/{Id}",e.Table.Name,e.Id);}
    }
    public void LoadStudio(UserSession actor,Action load)
    {
        actor.Demand(Domain.Security.SystemPermission.Design);
        Engine.Invoke("design",actor,()=>{load();return true;});
    }
    public T BuildReport<T>(UserSession actor,Func<T> build)=>Engine.Invoke("queries",actor,build);
    public UserSession Login(string userName,string password)=>Engine.Invoke("users",null,()=>Users.Login(userName,password));
    public void Dispose()
    {
        _records.RuleActionsRequested-=OnRuleActions;
        Engine.Dispose();
    }
}
