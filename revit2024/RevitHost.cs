using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace BimBatch2024;

public sealed class Application : IExternalApplication
{
    private static Workbench panel;
    private static RevitWorkbenchHost workbenchHost;
    private static readonly DockablePaneId PaneId = new DockablePaneId(new Guid("1a5dd487-545c-422c-bcdb-d8c8cad4950e"));
    private static readonly Lazy<FamilyIndex> library = new Lazy<FamilyIndex>(() =>
        new FamilyIndex(Input.DefaultRoot(), Input.CachePath()));
    internal static FamilyIndex Library => library.Value;
    private AgentPipe pipe;

    public Result OnStartup(UIControlledApplication app)
    {
        workbenchHost = new RevitWorkbenchHost();
        app.ControlledApplication.DocumentChanged += workbenchHost.Changed;
        panel = new Workbench(() => Library, workbenchHost);
        app.RegisterDockablePane(PaneId, "内嵌建模", new WorkbenchProvider(panel));
        app.Idling += HideRestored;
        var ribbon = app.CreateRibbonPanel("BIM Studio · 2024");
        var link = new PushButtonData("BimBatch2024.bridge", "外部协作", typeof(Application).Assembly.Location, typeof(BridgePanel).FullName);
        link.ToolTip = "复制当前进程的 MCP 配置，可选 PDF 索引。";
        link.LargeImage = BridgePanel.Badge(true);
        ribbon.AddItem(link);
        var button = new PushButtonData("BimBatch2024.open", "内嵌建模",
            typeof(Application).Assembly.Location, typeof(OpenPanel).FullName);
        button.LargeImage = BridgePanel.Badge(false);
        button.ToolTip = "展开或收起对话栏。查族、快速建模、确认任务。";
        ribbon.AddItem(button);
        app.ControlledApplication.ApplicationInitialized += InitializeBridge;
        pipe = new AgentPipe(() => Library, workbenchHost.BridgeContext, workbenchHost.BridgeElements,
            workbenchHost.CheckBridgeBinding, () => workbenchHost.BridgeReady, workbenchHost.BridgePreview,
            workbenchHost.QueryNative, workbenchHost.BridgePreviewNative, workbenchHost.ReferenceCatalog,
            workbenchHost.PreviewReference, (command, token) => workbenchHost.CallReference(command, token, false));
        pipe.Start();
        return Result.Succeeded;
    }

    private static void InitializeBridge(object sender, ApplicationInitializedEventArgs args)
    {
        try { workbenchHost.Connect(); }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
    }

    public Result OnShutdown(UIControlledApplication app)
    {
        app.Idling -= HideRestored;
        app.ControlledApplication.ApplicationInitialized -= InitializeBridge;
        app.ControlledApplication.DocumentChanged -= workbenchHost.Changed;
        pipe?.Dispose();
        panel?.Dispose();
        return Result.Succeeded;
    }

    private static bool opened;
    private void HideRestored(object sender, Autodesk.Revit.UI.Events.IdlingEventArgs args)
    {
        if (opened || !(sender is UIApplication ui)) return;
        try {
            if (!DockablePane.PaneExists(PaneId)) return;
            var pane = ui.GetDockablePane(PaneId);
            if (pane.IsShown()) pane.Hide();
            opened = true;
        } catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
    }
    internal static void ConnectBridge() => workbenchHost.Connect();
    internal static void Show(UIApplication app)
    {
        workbenchHost.Connect();
        opened = true;
        var pane = app.GetDockablePane(PaneId);
        if (pane.IsShown()) pane.Hide(); else pane.Show();
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class OpenPanel : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        Application.Show(data.Application);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class BridgePanel : IExternalCommand
{
    internal static System.Windows.Media.ImageSource Badge(bool link)
    {
        var g = new System.Windows.Media.DrawingGroup();
        using (var c = g.Open()) {
            var ink = new System.Windows.Media.SolidColorBrush(link ? System.Windows.Media.Color.FromRgb(8,121,116) : System.Windows.Media.Color.FromRgb(40,65,91));
            c.DrawRoundedRectangle(ink,null,new System.Windows.Rect(1,1,30,30),8,8);
            var pen = new System.Windows.Media.Pen(System.Windows.Media.Brushes.White,2);
            c.DrawGeometry(null,pen,System.Windows.Media.Geometry.Parse(link ?
                "M14,12 L18,8 A5,5 0 0 1 25,15 L21,19 M18,20 L14,24 A5,5 0 0 1 7,17 L11,13 M12,20 L20,12" :
                "M7,8 H25 V21 H16 L11,25 V21 H7 Z M11,13 H21 M11,17 H17"));
        }
        var image = new System.Windows.Media.DrawingImage(g); image.Freeze(); return image;
    }
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        try {
            Application.ConnectBridge();
            int pid = System.Diagnostics.Process.GetCurrentProcess().Id;
            string root = Path.GetDirectoryName(typeof(BridgePanel).Assembly.Location);
            string entry = Path.Combine(root,"Revit2024.Mcp.cjs");
            if (!File.Exists(entry)) throw new FileNotFoundException("请使用完整安装包安装 MCP 组件。");
            var win = new System.Windows.Window { Title="BIM Studio   /   外部协作", Width=456, SizeToContent=System.Windows.SizeToContent.Height,
                ResizeMode=System.Windows.ResizeMode.NoResize, WindowStartupLocation=System.Windows.WindowStartupLocation.CenterOwner,
                Background=System.Windows.Media.Brushes.White, FontFamily=new System.Windows.Media.FontFamily("Microsoft YaHei UI") };
            new System.Windows.Interop.WindowInteropHelper(win).Owner=data.Application.MainWindowHandle;
            var stack=new System.Windows.Controls.StackPanel { Margin=new System.Windows.Thickness(26) };
            win.Content=stack;
            var teal=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(8,121,116));
            System.Windows.Controls.TextBlock Label(string text, double size=13) {
                var label=new System.Windows.Controls.TextBlock {Text=text,FontSize=size,TextWrapping=System.Windows.TextWrapping.Wrap,
                    Foreground=System.Windows.Media.Brushes.DarkSlateGray,Margin=new System.Windows.Thickness(0,0,0,12)};
                stack.Children.Add(label);return label;
            }
            System.Windows.Controls.Button Btn(string text,bool primary=false) {
                var b=new System.Windows.Controls.Button { Content=text,Height=38,Cursor=System.Windows.Input.Cursors.Hand,
                    Background=primary?teal:System.Windows.Media.Brushes.WhiteSmoke,Foreground=primary?System.Windows.Media.Brushes.White:teal,
                    BorderThickness=new System.Windows.Thickness(0),Margin=new System.Windows.Thickness(0,0,0,10)};
                stack.Children.Add(b);return b;
            }
            Label("REVIT  2024     /     MCP  1.2     ·     PID  "+pid,12).Foreground=teal;
            Label("连接外部 Agent",23).FontWeight=System.Windows.FontWeights.SemiBold;
            Label("将配置合并到客户端的 mcpServers。需要 Node.js，重启 Revit 后请重新复制。无需展开对话栏。");
            string dir=null;
            var status=Label("图纸访问已关闭");
            var choose=Btn("选择 PDF 索引  ·  manifest.json");
            choose.Click+=(s,e)=>{
                if(dir!=null){dir=null;status.Text="图纸访问已关闭";choose.Content="选择 PDF 索引  ·  manifest.json";return;}
                var picker=new Microsoft.Win32.OpenFileDialog {Filter="图纸索引|manifest.json",CheckFileExists=true};
                if(picker.ShowDialog(win)!=true||!string.Equals(Path.GetFileName(picker.FileName),"manifest.json",StringComparison.OrdinalIgnoreCase))return;
                dir=Path.GetDirectoryName(picker.FileName);status.Text="将允许读取整个索引目录\n"+dir;choose.Content="取消关联";
            };
            var copy=Btn("复制 MCP 配置",true);
            var note=Label("待审批的写入请在「内嵌建模」中确认。",12);
            copy.Click+=(s,e)=>{
                try {
                    var env=new Dictionary<string,string>();
                    if(dir!=null)env["BIMBATCH_DRAWING_INDEX"]=dir;
                    var servers=new Dictionary<string,object>{{"revit-2024",new { command="node",args=new[]{entry,"--pid",pid.ToString()},env }}};
                    System.Windows.Clipboard.SetText(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {mcpServers=servers}));
                    note.Text="已复制。请在客户端重新加载配置。";
                } catch(Exception ex){note.Text=ex.Message;}
            };
            win.ShowDialog();return Result.Succeeded;
        } catch(Exception ex){message=ex.Message;return Result.Failed;}
    }
}

internal interface IWorkbenchHost : IDisposable
{
    Task<Plan> Prepare(BatchRequest request, FamilyIndex index, Dictionary<string, FamilyHit> hits, string documentToken = null);
    Task<BatchResult> Apply(Plan last, BatchRequest request, FamilyIndex index, Dictionary<string, FamilyHit> hits);
    Task<bool> Locate(Plan last, long id);
    string PreviewReference(ReferenceCommand request);
    string ReferencePrompt(string prompt);
    Task<(string Token, object Context, long ViewId, long[] SelectionIds)> ReferenceContext();
    Task<(string Token, string Title)> BindReference(string token);
    Task<object> CallReference(ReferenceCommand request, string token, bool approval);
    Task<NativePreview> InspectNative(NativePlan plan, string token = null);
    Task<BatchResult> ApplyNative(NativePreview plan);
    Task<object> QueryNative(NativeQuery request, string token = null);
    Task<DoorMovePlan> PreviewDoor(LevelHint target);
    Task<string> MoveDoor(DoorMovePlan plan);
}

internal sealed class WorkbenchProvider : IDockablePaneProvider
{
    private readonly Workbench control;
    internal WorkbenchProvider(Workbench control) { this.control = control; }
    public void SetupDockablePane(DockablePaneProviderData data)
    {
        data.FrameworkElement = control;
        data.InitialState = new DockablePaneState { DockPosition = DockPosition.Right };
        data.VisibleByDefault = false;
    }
}

internal sealed partial class RevitWorkbenchHost : IWorkbenchHost, IExternalEventHandler
{
    private Action<UIApplication> work;
    private ExternalEvent external;
    private readonly object dispatch = new object();
    private readonly Dispatcher uiDispatcher = Dispatcher.CurrentDispatcher;
    private readonly ReferenceTools reference = new ReferenceTools();
    private readonly List<(Document Doc, string Token)> documents = new List<(Document, string)>();

    internal void Connect()
    {
        lock (dispatch) { if (external == null) external = ExternalEvent.Create(this); }
    }

    public Task<Plan> Prepare(BatchRequest request, FamilyIndex index, Dictionary<string, FamilyHit> hits, string documentToken = null) =>
        Queue(app => Executor.Prepare(string.IsNullOrEmpty(documentToken) ? app.ActiveUIDocument?.Document :
            RequireDocument(app, documentToken), request, index, hits));

    public Task<BatchResult> Apply(Plan last, BatchRequest request, FamilyIndex index, Dictionary<string, FamilyHit> hits) =>
        Queue(app =>
        {
            var doc = app.ActiveUIDocument?.Document;
            if (!last.Document.IsValidObject || doc == null || !doc.Equals(last.Document))
                throw new InvalidOperationException("活动项目已改变，请重新预检。");
            return Executor.Apply(Executor.Prepare(doc, request, index, hits), index);
        });

    public Task<DoorMovePlan> PreviewDoor(LevelHint target) => Queue(app => DoorMove.Prepare(app.ActiveUIDocument, target));
    public Task<string> MoveDoor(DoorMovePlan plan) => Queue(app => DoorMove.Apply(app.ActiveUIDocument, plan));

    public Task<bool> Locate(Plan last, long id) => Queue(app =>
    {
        var uiDoc = app.ActiveUIDocument;
        var element = new ElementId(id);
        if (last?.Document == null || !last.Document.IsValidObject || uiDoc == null ||
            !uiDoc.Document.Equals(last.Document) || uiDoc.Document.GetElement(element) == null)
            throw new InvalidOperationException("请切回原项目，并确认构件仍然存在。");
        uiDoc.Selection.SetElementIds(new[] { element });
        uiDoc.ShowElements(element);
        return true;
    });

    public Task<NativePreview> InspectNative(NativePlan plan, string token = null) =>
        Queue(app => NativePlanHost.Preview(string.IsNullOrEmpty(token) ? app.ActiveUIDocument?.Document : RequireDocument(app, token), plan));

    public Task<BatchResult> ApplyNative(NativePreview plan) =>
        Queue(app => NativePlanHost.Apply(app.ActiveUIDocument?.Document, plan));

    public Task<object> QueryNative(NativeQuery request, string token = null) =>
        Queue(app =>
        {
            var doc = string.IsNullOrEmpty(token) ? app.ActiveUIDocument?.Document : RequireDocument(app, token);
            if (doc == null) throw new BridgeCallException("no_document", "请先打开项目。");
            return NativeQueries.Run(doc, request);
        });

    internal async Task<object> BridgePreviewNative(string token, NativePlan plan)
    {
        var result = await InspectNative(plan, token).ConfigureAwait(false);
        return new { documentToken = token, canSubmit = result.Ready, count = result.Rows.Count,
            rows = result.Rows.Take(200).ToArray(), truncated = result.Rows.Count > 200 };
    }

    public Task<(string Token, string Title)> BindReference(string token) => Queue(app =>
    {
        var doc = string.IsNullOrEmpty(token) ? app.ActiveUIDocument?.Document : RequireDocument(app, token);
        if (doc == null) throw new BridgeCallException("no_document", "请打开 Revit 项目。");
        return (DocumentToken(doc), doc.Title);
    });

    public string PreviewReference(ReferenceCommand request) => reference.Inspect(request);

    public string ReferencePrompt(string prompt) => reference.ForPrompt(prompt);

    public Task<(string Token, object Context, long ViewId, long[] SelectionIds)> ReferenceContext() => Queue(app =>
    {
        var ui = app.ActiveUIDocument;
        if (ui == null) return (null, (object)null, 0L, Array.Empty<long>());
        var doc = ui.Document;
        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(level => level.ProjectElevation).Take(36)
            .Select(level => new { id = level.Id.Value, name = level.Name, elevationMm = level.ProjectElevation * 304.8 }).ToArray();
        var selection = ui.Selection.GetElementIds().Select(id => id.Value).ToArray();
        return (DocumentToken(doc), (object)new { levels, viewId = ui.ActiveView.Id.Value,
            selectionIds = selection.Take(20).ToArray(), selectionCount = selection.Length }, ui.ActiveView.Id.Value, selection);
    });

    public Task<object> CallReference(ReferenceCommand request, string token, bool approval) =>
        Queue(app =>
        {
            if (!string.IsNullOrEmpty(token)) RequireDocument(app, token);
            if (app.ActiveUIDocument?.Document == null)
                throw new BridgeCallException("no_document", "请打开 Revit 项目。");
            return reference.Invoke(app, request, approval);
        });

    internal object ReferenceCatalog(string filter) => reference.Catalog(filter);

    internal bool BridgeReady { get { lock (dispatch) return external != null; } }

    internal Task<object> BridgeContext() => Queue<object>(app =>
    {
        var ui = app.ActiveUIDocument;
        if (ui?.Document == null) return new { document = (object)null };
        var doc = ui.Document;
        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(item => item.Elevation).Select(item => new { id = item.Id.Value, name = item.Name, elevationM = item.Elevation * .3048, projectElevationMm = item.ProjectElevation * 304.8 }).ToList();
        var ids = ui.Selection.GetElementIds();
        return new
        {
            document = new { documentToken = DocumentToken(doc), title = doc.Title, readOnly = doc.IsReadOnly, familyDocument = doc.IsFamilyDocument },
            view = new { id = ui.ActiveView.Id.Value, name = ui.ActiveView.Name, type = ui.ActiveView.ViewType.ToString() },
            levels = levels.Take(500).ToArray(), levelCount = levels.Count,
            selection = ids.Take(100).Select(id => ReadElement(doc.GetElement(id), id)).ToArray(), selectionCount = ids.Count
        };
    });

    internal Task<object> BridgeElements(string token, long[] ids) => Queue<object>(app =>
    {
        var doc = RequireDocument(app, token);
        return new { documentToken = token, elements = ids.Select(id => NativeQueries.Geometry(doc,id)).ToArray() };
    });

    internal Task<object> BridgePreview(string token, BatchRequest request, FamilyIndex index, Dictionary<string, FamilyHit> hits) =>
        Queue<object>(app =>
        {
            var plan = Executor.Prepare(RequireDocument(app, token), request, index, hits);
            return new { documentToken = token, canSubmit = plan.Ready, count = plan.Rows.Count,
                rows = plan.Rows.Take(200).Select(row => row.Result).ToList(), truncated = plan.Rows.Count > 200 };
        });

    internal Task<bool> CheckBridgeBinding(string token) => Queue(app =>
    {
        RequireDocument(app, token);
        return true;
    });

    private Document RequireDocument(UIApplication app, string token)
    {
        var doc = app.ActiveUIDocument?.Document;
        if (doc == null) throw new BridgeCallException("no_document", "请在 Revit 中打开目标项目。");
        if (!string.Equals(DocumentToken(doc), token, StringComparison.Ordinal))
            throw new BridgeCallException("document_changed", "活动项目已经改变。请重新读取项目上下文。");
        return doc;
    }

    private string DocumentToken(Document doc)
    {
        documents.RemoveAll(entry => !entry.Doc.IsValidObject);
        var existing = documents.FirstOrDefault(entry => entry.Doc.Equals(doc));
        if (existing.Token != null) return existing.Token;
        var token = Guid.NewGuid().ToString("N");
        documents.Add((doc, token));
        return token;
    }

    private static object ReadElement(Element element, ElementId id)
    {
        if (element == null) return new { id = id.Value, exists = false };
        var instance = element as FamilyInstance;
        object location = null;
        if (element.Location is LocationPoint point) location = Coordinates(point.Point);
        else if (element.Location is LocationCurve curve && curve.Curve.IsBound)
            location = new { start = Coordinates(curve.Curve.GetEndPoint(0)), end = Coordinates(curve.Curve.GetEndPoint(1)) };
        return new
        {
            id = id.Value, exists = true, name = element.Name, category = element.Category?.Name,
            family = instance?.Symbol?.Family?.Name, type = instance?.Symbol?.Name,
            levelId = element.LevelId == ElementId.InvalidElementId ? (long?)null : element.LevelId.Value,
            hostId = instance?.Host?.Id.Value, locationMm = location
        };
    }

    private static object Coordinates(XYZ point) => new { x = point.X * 304.8, y = point.Y * 304.8, z = point.Z * 304.8 };

    private Task<T> Queue<T>(Func<UIApplication, T> job)
    {
        lock (dispatch)
        {
            if (external == null)
                throw new BridgeCallException("host_not_ready", "Revit 后台执行器尚未就绪，可先打开一次 AI 建模侧栏。");
            if (work != null)
                throw new BridgeCallException("host_busy", "Revit 正在处理另一项请求，请稍后重试。");
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<UIApplication> submitted = app =>
            {
                try { result.TrySetResult(job(app)); }
                catch (Exception ex) { result.TrySetException(ex); }
            };
            work = submitted;
            // Raise on the dispatcher after the preceding Revit callback can return.
            // The dispatcher message also wakes a Revit window that is waiting for input.
            try
            {
                uiDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    lock (dispatch)
                    {
                        if (!ReferenceEquals(work, submitted)) return;
                        try
                        {
                            var raised = external.Raise();
                            if (raised == ExternalEventRequest.Accepted || raised == ExternalEventRequest.Pending) return;
                            throw new BridgeCallException("host_busy", "Revit 当前未接收任务，请退出模态命令后重试。");
                        }
                        catch (Exception ex)
                        {
                            work = null;
                            result.TrySetException(ex);
                        }
                    }
                }));
            }
            catch
            {
                work = null;
                throw;
            }
            _ = ExpirePending();
            return result.Task;

            async Task ExpirePending()
            {
                await Task.Delay(6000).ConfigureAwait(false);
                lock (dispatch)
                {
                    if (!ReferenceEquals(work, submitted)) return;
                    work = null;
                    result.TrySetException(new BridgeCallException("host_busy", "Revit 等待空闲超时，任务尚未开始。"));
                }
            }
        }
    }

    public void Execute(UIApplication app)
    {
        Action<UIApplication> job;
        lock (dispatch) { job = work; work = null; }
        job?.Invoke(app);
    }

    public string GetName() => "BIM Batch 2024";
    public void Dispose()
    {
        lock (dispatch) { external?.Dispose(); external = null; work = null; }
    }

}

internal sealed class Plan
{
    internal Document Document;
    internal string DocumentTitle;
    internal string BatchId;
    internal List<PlannedRow> Rows = new List<PlannedRow>();
    internal bool Ready => Rows.All(row => row.Result.Status != "blocked");
}

internal sealed class PlannedRow
{
    internal Placement Input;
    internal Level Level;
    internal Wall Wall;
    internal FamilySymbol Symbol;
    internal FamilyHit Candidate;
    internal XYZ Point;
    internal string Signature;
    internal RowResult Result;
}

internal sealed class BatchResult
{
    internal bool Committed;
    internal List<RowResult> Rows = new List<RowResult>();
    internal List<string> Warnings = new List<string>();
}

internal static class Executor
{
    private static readonly Guid SchemaId = new Guid("e56a4983-b401-4f5c-b3cf-2b024e0aba60");
    private const double HostTolerance = 50.0 / 304.8;

    internal static Plan Prepare(Document doc, BatchRequest request, FamilyIndex index,
        Dictionary<string, FamilyHit> hits)
    {
        if (doc == null || doc.IsFamilyDocument || doc.IsReadOnly || doc.IsLinked)
            throw new InvalidOperationException("请打开一个可编辑的 Revit 项目。");
        var plan = new Plan { Document = doc, DocumentTitle = doc.Title, BatchId = request.BatchId };
        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .ToDictionary(level => level.Name, StringComparer.OrdinalIgnoreCase);
        var families = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
            .ToLookup(family => family.Name, StringComparer.OrdinalIgnoreCase);
        var previous = FindExisting(doc, request.BatchId);
        foreach (var row in request.Rows)
        {
            var signature = Signature(row);
            var item = new PlannedRow { Input = row, Signature = signature };
            plan.Rows.Add(item);
            try
            {
                if (previous.TryGetValue(row.Key, out var existing))
                {
                    var schema = Schema.Lookup(SchemaId);
                    if (existing.Count != 1 || existing[0].GetEntity(schema).Get<string>("Signature") != signature)
                        throw new InvalidOperationException("同编号已有不同或重复的构件，请核对后更换行编号。");
                    item.Result = Result(row, "existing", "同一批次已创建", existing[0].Id.Value);
                    continue;
                }
                if (!levels.TryGetValue(row.Level, out item.Level))
                    throw new InvalidOperationException("项目中找不到楼层“" + row.Level + "”。");
                item.Wall = row.WallId > 0 ? doc.GetElement(new ElementId(row.WallId)) as Wall : null;
                if (row.WallId > 0 && item.Wall == null) throw new InvalidOperationException("宿主墙不存在。");
                if (item.Wall != null && item.Wall.LevelId != ElementId.InvalidElementId && item.Wall.LevelId != item.Level.Id)
                    throw new InvalidOperationException("宿主墙的基准楼层与清单不一致。");
                item.Point = Point(item.Level, item.Wall, row);
                hits.TryGetValue(row.AssetId, out item.Candidate);
                if (row.AssetId.Length > 0 && item.Candidate == null)
                    throw new InvalidOperationException("族库编号已失效，请重新搜索。");
                var familyName = row.Family.Length > 0 ? row.Family : item.Candidate?.Name ?? "";
                var matching = families[familyName].ToArray();
                if (matching.Length > 1) throw new InvalidOperationException("项目中存在多个同名族。");
                if (matching.Length == 1) item.Symbol = Symbol(doc, matching[0], row.Type, item.Candidate?.HasTypeCatalog == true);
                if (item.Symbol != null)
                {
                    CheckPlacement(item.Symbol, item.Wall);
                    item.Result = Result(row, "ready", "已验证项目中的族和类型");
                }
                else if (item.Candidate != null && File.Exists(index.LocalPath(item.Candidate)))
                    item.Result = Result(row, "pending_load", "执行时载入，并验证实际族类型及宿主");
                else throw new InvalidOperationException("项目中缺少所选族或类型，请搜索并填写族库编号。");
            }
            catch (Exception ex) { item.Result = Result(row, "blocked", ex.Message); }
        }
        return plan;
    }

    internal static BatchResult Apply(Plan plan, FamilyIndex index)
    {
        var batch = new BatchResult { Rows = plan.Rows.Select(row => row.Result).ToList() };
        if (!plan.Ready) return batch;
        var writes = plan.Rows.Where(row => row.Result.Status != "existing").ToArray();
        if (writes.Length == 0) { batch.Committed = true; return batch; }
        using var transaction = new Transaction(plan.Document, "批量放族 · " + plan.BatchId);
        if (transaction.Start() != TransactionStatus.Started) throw new InvalidOperationException("Revit 未启动事务。");
        transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
            .SetClearAfterRollback(true).SetFailuresPreprocessor(new Failures(batch.Warnings)));
        var loaded = new Dictionary<string, FamilySymbol>(StringComparer.Ordinal);
        var schema = Schema.Lookup(SchemaId) ?? CreateSchema();
        PlannedRow current = null;
        try
        {
            foreach (var row in writes)
            {
                current = row;
                var symbol = row.Symbol ?? ResolveLoad(plan.Document, index, row, loaded);
                CheckPlacement(symbol, row.Wall);
                if (!symbol.IsActive) symbol.Activate();
                var structural = symbol.Category?.Id.Value == (long)BuiltInCategory.OST_StructuralColumns
                    ? StructuralType.Column : StructuralType.NonStructural;
                var instance = row.Wall == null
                    ? plan.Document.Create.NewFamilyInstance(row.Point, symbol, row.Level, structural)
                    : plan.Document.Create.NewFamilyInstance(row.Point, symbol, row.Wall, row.Level, structural);
                if (instance == null) throw new InvalidOperationException("Revit 未创建构件。");
                var record = new Entity(schema);
                record.Set("Batch", plan.BatchId);
                record.Set("Key", row.Input.Key);
                record.Set("Signature", row.Signature);
                instance.SetEntity(record);
                row.Result = Result(row.Input, "created", "已创建", instance.Id.Value);
            }
            current = null;
            if (transaction.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit 拒绝提交事务。");
            batch.Committed = true;
            foreach (var row in writes)
                if (!(plan.Document.GetElement(new ElementId(row.Result.ElementId)) is FamilyInstance))
                    row.Result = Result(row.Input, "readback_failed", "事务已提交，但构件 ID 未读回。");
        }
        catch (Exception ex)
        {
            if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
            foreach (var row in writes)
                row.Result = Result(row.Input, batch.Committed ? "readback_failed" : "rolled_back",
                    row == current || current == null ? ex.Message : "批次包含失败，已回滚。");
        }
        batch.Rows = plan.Rows.Select(row => row.Result).ToList();
        return batch;
    }

    private static FamilySymbol ResolveLoad(Document doc, FamilyIndex index, PlannedRow row,
        Dictionary<string, FamilySymbol> loaded)
    {
        var input = row.Input;
        var key = row.Candidate.AssetId + ":" + input.Type;
        if (loaded.TryGetValue(key, out var symbol)) return symbol;
        var path = index.LocalPath(row.Candidate);
        var prior = loaded.FirstOrDefault(pair => pair.Key.StartsWith(row.Candidate.AssetId + ":", StringComparison.Ordinal)).Value;
        if (row.Candidate.HasTypeCatalog)
        {
            if (input.Type.Length == 0) throw new InvalidOperationException("此族有类型目录，请填写确切的类型名。");
            doc.LoadFamilySymbol(path, input.Type, new KeepProjectValues(), out symbol);
        }
        else
        {
            Family family = prior?.Family;
            if (family == null) doc.LoadFamily(path, new KeepProjectValues(), out family);
            if (family != null) symbol = Symbol(doc, family, input.Type, false);
        }
        if (symbol == null)
            throw new InvalidOperationException("无法载入指定族类型，请确认 Revit 版本和类型名。");
        if (input.Family.Length > 0 && !string.Equals(input.Family, symbol.Family.Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("文件内的族名与清单不一致：" + symbol.Family.Name);
        loaded[key] = symbol;
        return symbol;
    }

    private static FamilySymbol Symbol(Document doc, Family family, string name, bool canLoad)
    {
        var symbols = family.GetFamilySymbolIds().Select(id => doc.GetElement(id)).OfType<FamilySymbol>().ToArray();
        if (name.Length > 0)
        {
            var symbol = symbols.SingleOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (symbol == null && !canLoad) throw new InvalidOperationException("找不到准确的族类型：" + name);
            return symbol;
        }
        if (symbols.Length != 1) throw new InvalidOperationException("此族有多个类型，请填入确切的类型名。");
        return symbols[0];
    }

    private static void CheckPlacement(FamilySymbol symbol, Wall wall)
    {
        var kind = symbol.Family.FamilyPlacementType;
        if (kind == FamilyPlacementType.OneLevelBased && wall == null) return;
        if (kind == FamilyPlacementType.OneLevelBasedHosted && wall != null &&
            (symbol.Category?.Id.Value == (long)BuiltInCategory.OST_Doors ||
             symbol.Category?.Id.Value == (long)BuiltInCategory.OST_Windows)) return;
        throw new InvalidOperationException("当前流程支持单标高族和指定宿主墙的门窗，当前族方式为 " + kind + "。");
    }

    private static XYZ Point(Level level, Wall wall, Placement row)
    {
        var point = new XYZ(row.X / 304.8, row.Y / 304.8, level.ProjectElevation + row.Offset / 304.8);
        if (wall == null) return point;
        if (!(wall.Location is LocationCurve location) || !location.Curve.IsBound)
            throw new InvalidOperationException("无法读取宿主墙定位曲线。");
        var curve = location.Curve;
        var z = curve.GetEndPoint(0).Z;
        var probe = new XYZ(point.X, point.Y, z);
        var projected = curve.Project(probe);
        if (projected == null || !curve.IsInside(projected.Parameter) || probe.DistanceTo(projected.XYZPoint) > HostTolerance)
            throw new InvalidOperationException("插入点距宿主墙定位线超过 50 mm，或位于墙段外。");
        return new XYZ(projected.XYZPoint.X, projected.XYZPoint.Y, point.Z);
    }

    private static Dictionary<string, List<Element>> FindExisting(Document doc, string batch)
    {
        var schema = Schema.Lookup(SchemaId);
        if (schema == null) return new Dictionary<string, List<Element>>();
        return new FilteredElementCollector(doc).WherePasses(new ExtensibleStorageFilter(SchemaId)).ToElements()
            .Where(element => element is FamilyInstance && element.GetEntity(schema).Get<string>("Batch") == batch)
            .GroupBy(element => element.GetEntity(schema).Get<string>("Key"), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
    }

    private static Schema CreateSchema()
    {
        var builder = new SchemaBuilder(SchemaId);
        builder.SetSchemaName("BimBatch2024Placement");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        foreach (var field in new[] { "Batch", "Key", "Signature" }) builder.AddSimpleField(field, typeof(string));
        return builder.Finish();
    }
    private static string Signature(Placement row)
    {
        var numbers = new[] { row.X, row.Y, row.Offset }.Select(value => value.ToString("R", CultureInfo.InvariantCulture));
        return string.Concat(new[] { row.Level, row.Family, row.Type, row.AssetId, row.WallId.ToString(CultureInfo.InvariantCulture) }
            .Concat(numbers).Select(value => value.Length + ":" + value));
    }
    private static RowResult Result(Placement row, string status, string text, long id = 0) =>
        new RowResult { Key = row.Key, Status = status, Message = text, ElementId = id };

    private sealed class KeepProjectValues : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool inUse, out bool overwrite) { overwrite = false; return true; }
        public bool OnSharedFamilyFound(Family family, bool inUse, out FamilySource source, out bool overwrite)
        { source = FamilySource.Project; overwrite = false; return true; }
    }

    internal sealed class Failures : IFailuresPreprocessor
    {
        private readonly List<string> messages;
        internal Failures(List<string> messages) { this.messages = messages; }
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var hasError = false;
            foreach (var message in accessor.GetFailureMessages())
            {
                messages.Add(message.GetDescriptionText());
                if (message.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(message);
                else hasError = true;
            }
            return hasError ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }
}
