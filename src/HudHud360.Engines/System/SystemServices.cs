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
    // Service access is cached: merely touching a property (event unsubscribe, cleanup on window
    // close) must never throw ObjectDisposedException once the engine is closing — the window's
    // Closed handlers routinely run after SystemSessions.Release has disposed this bus. Real
    // operations still go through Engine.Invoke/Enter inside the services and are denied after
    // disposal. (No service is ever restarted at runtime, so the cache cannot go stale.)
    private System.AuditService? _audit;
    private Security.UserService? _users;
    private NotificationService? _notifications;
    private RulesEngine? _rules;
    private AttachmentService? _files;
    private TaskService? _tasks;
    private ActionEngine? _actions;
    private WorkflowEngine? _workflows;
    private Operations.ComplexOperationsEngine? _operations;
    private BlockEngine? _blocks;
    private SearchService? _search;
    private VersionService? _versions;
    private Documents.OfficeService? _office;
    private QueryService? _queries;
    private TransactionEngine? _transactions;
    private Inventory.InventoryService? _inventory;
    private Warehouse.WarehouseEngine? _warehouse;
    private SystemDiagnostics? _diagnostics;
    private T Svc<T>(string name, ref T? slot) where T : class
    {
        try { return slot = Engine.Service<T>(name); }
        catch (ObjectDisposedException) when (slot is not null) { return slot; }
    }
    public System.AuditService Audit => Svc("audit", ref _audit);
    public Security.UserService Users => Svc("users", ref _users);
    public NotificationService Notifications => Svc("notifications", ref _notifications);
    public RulesEngine Rules => Svc("rules", ref _rules);
    public RecordService Records => Svc("records", ref _records);
    public AttachmentService Attachments => Svc("files", ref _files);
    public TaskService Tasks => Svc("tasks", ref _tasks);
    public ActionEngine Actions => Svc("actions", ref _actions);
    public WorkflowEngine Workflows => Svc("workflows", ref _workflows);
    public Operations.ComplexOperationsEngine Operations => Svc("operations", ref _operations);
    public BlockEngine Blocks => Svc("blocks", ref _blocks);
    public SearchService Search => Svc("search", ref _search);
    public VersionService Versions => Svc("versions", ref _versions);
    public Documents.OfficeService Office => Svc("office", ref _office);
    public QueryService Queries => Svc("queries", ref _queries);
    public TransactionEngine Transactions => Svc("transactions", ref _transactions);
    public Inventory.InventoryService Inventory => Svc("inventory", ref _inventory);
    public Warehouse.WarehouseEngine Warehouse => Svc("warehouse", ref _warehouse);
    public SystemDiagnostics Diagnostics => Svc("diagnostics", ref _diagnostics);
    public IExportService? Exporter { get; set; }
    public Plugins.IPluginInvoker? PluginInvoker { get; set; }
    private RecordService? _records;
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
        _records!.Transactions=Transactions;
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
        if (_records is not null) _records.RuleActionsRequested-=OnRuleActions;
        Engine.Dispose();
    }
}
